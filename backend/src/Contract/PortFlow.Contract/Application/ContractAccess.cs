using Dapper;

using Npgsql;

using Microsoft.EntityFrameworkCore;

using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure;
using PortFlow.Identity.Api;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;

using ContractEntity = PortFlow.Contract.Domain.Contract;

namespace PortFlow.Contract.Application;

public sealed class ContractAccess(ContractDbContext db, DbSession session, IDataScopeQuery scopes)
{
    public async Task<ContractEntity> ContractAsync(ICurrentUser? user, Guid id, CancellationToken ct = default)
    {
        var c = await db.Contracts.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new DomainException(ContractErrorCode.CTR_NOT_FOUND);
        await RequireScopeAsync(user, c, new(ContractErrorCode.CTR_NOT_FOUND), ct);
        return c;
    }

    public async Task<ContractEntity> ContractForUpdateAsync(ICurrentUser? user, Guid id, CancellationToken ct = default, bool nowait = false)
    {
        await LockAsync("SELECT id FROM contract.contract WHERE id=@id FOR NO KEY UPDATE" + (nowait ? " NOWAIT" : ""), id, ct);
        // A previous scope check may have tracked the old status before we waited for the lock.
        var tracked = db.Contracts.Local.FirstOrDefault(c => c.Id == id);
        db.ChangeTracker.DetectChanges();
        if (tracked is not null && db.Entry(tracked).State == EntityState.Unchanged)
        {
            var lines = db.ChangeTracker.Entries<ContractServiceLine>().Where(e => e.Property<Guid>("ContractId").CurrentValue == id).ToList();
            if (lines.All(e => e.State == EntityState.Unchanged))
            {
                await db.Entry(tracked).ReloadAsync(ct);
                foreach (var line in lines) line.State = EntityState.Detached;
                tracked.PrepareServicesReload();
                var collection = db.Entry(tracked).Collection<ContractServiceLine>("_services");
                collection.IsLoaded = false;
                await collection.LoadAsync(ct);
            }
        }
        return await ContractAsync(user, id, ct);
    }

    public async Task<Addendum> AddendumForUpdateAsync(ICurrentUser? user, Guid id, CancellationToken ct = default, bool nowait = false)
    {
        await LockAsync("SELECT id FROM contract.addendum WHERE id=@id FOR NO KEY UPDATE" + (nowait ? " NOWAIT" : ""), id, ct);
        var tracked = db.Addenda.Local.FirstOrDefault(a => a.Id == id);
        if (tracked is not null && db.Entry(tracked).State == EntityState.Unchanged)
            await db.Entry(tracked).ReloadAsync(ct);
        return await AddendumAsync(user, id, ct);
    }

    private async Task LockAsync(string sql, Guid id, CancellationToken ct)
    {
        if (!session.InTransaction)
            throw new InvalidOperationException("F04 document locks require an active transaction");
        var conn = await session.OpenAsync(ct);
        // NO KEY UPDATE serializes status/content changes while allowing child FK inserts (KEY SHARE).
        try { await conn.ExecuteAsync(new CommandDefinition(sql, new { id }, session.Transaction, cancellationToken: ct)); }
        catch (PostgresException ex) when (ex.SqlState == "55P03") { throw new DomainException(ContractErrorCode.CTR_VERSION_CONFLICT, "Concurrent document operation; retry cancellation"); }
    }

    public async Task<Addendum> AddendumAsync(ICurrentUser? user, Guid id, CancellationToken ct = default)
    {
        var a = await db.Addenda.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new DomainException(AddendumErrorCode.ADD_NOT_FOUND);
        var c = await db.Contracts.FirstOrDefaultAsync(c => c.Id == a.ContractId, ct) ?? throw new DomainException(AddendumErrorCode.ADD_NOT_FOUND);
        await RequireScopeAsync(user, c, new(AddendumErrorCode.ADD_NOT_FOUND), ct);
        return a;
    }

    public Task<Guid?> DepartmentFilterAsync(ICurrentUser? user, CancellationToken ct = default) => user is null ? Task.FromResult<Guid?>(null) : scopes.DepartmentFilterAsync(user, ct);
    private async Task RequireScopeAsync(ICurrentUser? user, ContractEntity c, DomainException error, CancellationToken ct)
    {
        var d = await DepartmentFilterAsync(user, ct);
        if (d is not null && d != c.OwnerDepartmentId)
            throw error;
    }
}