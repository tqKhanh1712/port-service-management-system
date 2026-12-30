using Mono.Cecil;
using Mono.Cecil.Cil;
using PortFlow.Contract.Application;
using PortFlow.Contract.Domain;
using ContractEntity = PortFlow.Contract.Domain.Contract;

namespace PortFlow.Tests.Contract;

[Trait("Category", "Architecture")]
public sealed class ContractApprovalArchitectureTests
{
    private static readonly Dictionary<string, string> ApprovalOwners = new()
    {
        [typeof(ContractEntity).FullName!] = typeof(ContractApprovalHandler).FullName!,
        [typeof(Addendum).FullName!] = typeof(AddendumApprovalHandler).FullName!
    };

    [Fact]
    public void OnlyCorrespondingApprovalHandlerMayCallMarkApproved()
    {
        using var module = ModuleDefinition.ReadModule(typeof(ContractEntity).Assembly.Location);
        Assert.Empty(Violations(module));
        foreach (var aggregate in new[] { typeof(ContractEntity), typeof(Addendum) })
            Assert.True(aggregate.GetMethod("MarkApproved", System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance)!.IsAssembly);
    }

    [Theory]
    [InlineData("PortFlow.Contract.Domain.Contract")]
    [InlineData("PortFlow.Contract.Domain.Addendum")]
    public void RuleDetectsAnUnauthorizedCaller(string aggregate)
    {
        using var module = ModuleDefinition.ReadModule(typeof(ContractEntity).Assembly.Location);
        var rogue = new TypeDefinition("PortFlow.Contract.Application", "UnauthorizedApprover",
            TypeAttributes.Public, module.TypeSystem.Object);
        module.Types.Add(rogue);
        var caller = new MethodDefinition("Approve", MethodAttributes.Public, module.TypeSystem.Void);
        rogue.Methods.Add(caller);
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Call,
            module.GetType(aggregate).Methods.Single(m => m.Name == "MarkApproved")));
        Assert.Contains(Violations(module), v => v.Contains("UnauthorizedApprover"));
    }

    private static IEnumerable<string> Violations(ModuleDefinition module)
    {
        foreach (var type in module.Types.SelectMany(Descendants))
        foreach (var method in type.Methods.Where(m => m.HasBody))
        foreach (var instruction in method.Body.Instructions)
        {
            if (instruction.Operand is not MethodReference target || target.Name != "MarkApproved" ||
                !ApprovalOwners.TryGetValue(target.DeclaringType.FullName, out var allowed)) continue;
            // Async calls are emitted into a nested state machine, not the handler method itself.
            var owner = type;
            while (owner.DeclaringType is not null) owner = owner.DeclaringType;
            if (owner.FullName != allowed)
                yield return $"{method.FullName} calls {target.FullName}";
        }
    }

    private static IEnumerable<TypeDefinition> Descendants(TypeDefinition type) =>
        new[] { type }.Concat(type.NestedTypes.SelectMany(Descendants));
}
