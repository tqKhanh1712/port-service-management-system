using Microsoft.Extensions.DependencyInjection;
using PortFlow.Identity.Infrastructure.Security;
using PortFlow.Tests.Support;

namespace PortFlow.Tests.Customer;

[CollectionDefinition("Customer integration")]
public sealed class CustomerIntegrationCollection : ICollectionFixture<IntegrationFixture>;

[Collection("Customer integration")]
public abstract class CustomerIntegrationTest(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await ResetIdentityStateAsync();
        Fixture.App.Services.GetRequiredService<IRolePermissions>().EvictAll();
    }

    private async Task ResetIdentityStateAsync()
    {
        await ExecuteAsync("""
            TRUNCATE TABLE identity.delegation,
                           identity.user_role,
                           identity.app_user,
                           identity.department,
                           identity.role,
                           identity.document_type
            RESTART IDENTITY CASCADE;

            INSERT INTO identity.role (code, name, permissions, data_scope, system) VALUES
                ('SALES', 'Nhân viên Kinh doanh', ARRAY[
                    'Customer.Read', 'Customer.Create', 'Customer.Update',
                    'Contract.Read', 'Contract.Create', 'Contract.Update', 'Contract.Submit', 'Contract.Clone',
                    'Addendum.Create', 'Addendum.Submit',
                    'PriceList.Read', 'PriceList.Create', 'PriceList.Submit',
                    'Workflow.Act', 'PaymentSheet.Read', 'ESign.Read', 'AI.Use'], 'DEPARTMENT', true),
                ('SALES_MANAGER', 'Trưởng phòng Kinh doanh', ARRAY[
                    'Customer.Read', 'Customer.Create', 'Customer.Update', 'Customer.Suspend',
                    'Contract.Read', 'Contract.Create', 'Contract.Update', 'Contract.Submit', 'Contract.Cancel', 'Contract.Clone',
                    'Addendum.Create', 'Addendum.Submit',
                    'PriceList.Read', 'PriceList.Create', 'PriceList.Submit',
                    'Workflow.Act', 'PaymentSheet.Read', 'ESign.Read', 'Audit.Read', 'AI.Use'], 'DEPARTMENT', true),
                ('OPERATIONS', 'Nhân viên Khai thác', ARRAY[
                    'Volume.Read', 'Volume.Record', 'Volume.Lock', 'Volume.Import',
                    'Contract.Read', 'Workflow.Act', 'AI.Use'], 'ALL', true),
                ('OPERATIONS_LEAD', 'Trưởng phòng Khai thác', ARRAY[
                    'Volume.Read', 'Volume.Record', 'Volume.Lock', 'Volume.Import', 'Volume.ReopenPeriod',
                    'Contract.Read', 'Workflow.Act', 'Audit.Read', 'AI.Use'], 'ALL', true),
                ('ACCOUNTANT', 'Kế toán', ARRAY[
                    'PaymentSheet.Read', 'PaymentSheet.Create', 'PaymentSheet.Reconcile', 'PaymentSheet.Submit',
                    'PaymentSheet.SendESign', 'PaymentSheet.Publish', 'PaymentSheet.Adjust',
                    'Volume.Read', 'PriceList.Read', 'Contract.Read',
                    'ESign.Read', 'ESign.Cancel', 'ESign.Retry', 'Workflow.Act', 'AI.Use'], 'ALL', true),
                ('CHIEF_ACCOUNTANT', 'Kế toán trưởng', ARRAY[
                    'PaymentSheet.Read', 'PaymentSheet.Create', 'PaymentSheet.Reconcile', 'PaymentSheet.Submit',
                    'PaymentSheet.SendESign', 'PaymentSheet.Publish', 'PaymentSheet.Adjust',
                    'Volume.Read', 'PriceList.Read', 'Contract.Read',
                    'ESign.Read', 'ESign.Cancel', 'ESign.Retry', 'Workflow.Act', 'Audit.Read', 'AI.Use'], 'ALL', true),
                ('LEGAL', 'Pháp chế', ARRAY[
                    'Contract.Read', 'Workflow.Act', 'Audit.Read', 'AI.Use'], 'ALL', true),
                ('DIRECTOR', 'Ban Giám đốc', ARRAY[
                    'Customer.Read', 'Contract.Read', 'PriceList.Read', 'Volume.Read', 'PaymentSheet.Read',
                    'ESign.Read', 'Audit.ReadAll', 'Workflow.Act', 'AI.Use', 'Delegation.Manage'], 'ALL', true),
                ('ADMIN', 'Quản trị', ARRAY[
                    'User.Admin', 'Role.Admin', 'DocumentType.Admin', 'Workflow.Admin', 'System.Admin',
                    'Audit.ReadAll', 'Delegation.Manage'], 'ALL', true);

            INSERT INTO identity.document_type (code, name, requires_esign, workflow_key, active, submit_requirements) VALUES
                ('CONTRACT', 'Hợp đồng', true, 'CONTRACT', true, '{}'::jsonb),
                ('ADDENDUM', 'Phụ lục hợp đồng', false, 'ADDENDUM', true, '{}'::jsonb),
                ('PRICE_LIST', 'Bảng giá', false, 'PRICE_LIST', true, '{}'::jsonb),
                ('PAYMENT_SHEET', 'Bảng thanh toán', true, 'PAYMENT_SHEET', true, '{}'::jsonb);

            INSERT INTO identity.department (id, code, name) VALUES
                ('0192f0a0-0000-7000-8000-000000000001', 'KD', 'Phòng Kinh doanh'),
                ('0192f0a0-0000-7000-8000-000000000002', 'KT', 'Phòng Khai thác'),
                ('0192f0a0-0000-7000-8000-000000000003', 'KTOAN', 'Phòng Kế toán'),
                ('0192f0a0-0000-7000-8000-000000000004', 'PC', 'Phòng Pháp chế'),
                ('0192f0a0-0000-7000-8000-000000000005', 'BGD', 'Ban Giám đốc'),
                ('0192f0a0-0000-7000-8000-000000000006', 'IT', 'Phòng Công nghệ thông tin');

            INSERT INTO identity.app_user (id, username, full_name, email, department_id, active, sync_source) VALUES
                ('0192f0a1-0000-7000-8000-000000000001', 'sales01', 'Nguyễn Văn An', 'an.nv@abc.vn', '0192f0a0-0000-7000-8000-000000000001', true, 'SEED'),
                ('0192f0a1-0000-7000-8000-000000000002', 'salesmgr', 'Trần Thị Bình', 'binh.tt@abc.vn', '0192f0a0-0000-7000-8000-000000000001', true, 'SEED'),
                ('0192f0a1-0000-7000-8000-000000000003', 'ops01', 'Lê Văn Cường', 'cuong.lv@abc.vn', '0192f0a0-0000-7000-8000-000000000002', true, 'SEED'),
                ('0192f0a1-0000-7000-8000-000000000010', 'opslead', 'Trần Đình Trọng', 'trong.td@abc.vn', '0192f0a0-0000-7000-8000-000000000002', true, 'SEED'),
                ('0192f0a1-0000-7000-8000-000000000004', 'acc01', 'Phạm Thị Dung', 'dung.pt@abc.vn', '0192f0a0-0000-7000-8000-000000000003', true, 'SEED'),
                ('0192f0a1-0000-7000-8000-000000000005', 'chiefacc', 'Bùi Văn Khoa', 'khoa.bv@abc.vn', '0192f0a0-0000-7000-8000-000000000003', true, 'SEED'),
                ('0192f0a1-0000-7000-8000-000000000006', 'legal01', 'Hoàng Văn Em', 'em.hv@abc.vn', '0192f0a0-0000-7000-8000-000000000004', true, 'SEED'),
                ('0192f0a1-0000-7000-8000-000000000007', 'director', 'Võ Thị Giang', 'giang.vt@abc.vn', '0192f0a0-0000-7000-8000-000000000005', true, 'SEED'),
                ('0192f0a1-0000-7000-8000-000000000008', 'director2', 'Đỗ Văn Hải', 'hai.dv@abc.vn', '0192f0a0-0000-7000-8000-000000000005', true, 'SEED'),
                ('0192f0a1-0000-7000-8000-000000000009', 'admin', 'Quản Trị', 'admin@abc.vn', '0192f0a0-0000-7000-8000-000000000006', true, 'SEED');

            UPDATE identity.department SET head_user_id = '0192f0a1-0000-7000-8000-000000000002' WHERE code = 'KD';
            UPDATE identity.department SET head_user_id = '0192f0a1-0000-7000-8000-000000000010' WHERE code = 'KT';
            UPDATE identity.department SET head_user_id = '0192f0a1-0000-7000-8000-000000000005' WHERE code = 'KTOAN';
            UPDATE identity.department SET head_user_id = '0192f0a1-0000-7000-8000-000000000007' WHERE code = 'BGD';

            INSERT INTO identity.user_role (user_id, role_code) VALUES
                ('0192f0a1-0000-7000-8000-000000000001', 'SALES'),
                ('0192f0a1-0000-7000-8000-000000000002', 'SALES_MANAGER'),
                ('0192f0a1-0000-7000-8000-000000000003', 'OPERATIONS'),
                ('0192f0a1-0000-7000-8000-000000000010', 'OPERATIONS_LEAD'),
                ('0192f0a1-0000-7000-8000-000000000004', 'ACCOUNTANT'),
                ('0192f0a1-0000-7000-8000-000000000005', 'CHIEF_ACCOUNTANT'),
                ('0192f0a1-0000-7000-8000-000000000006', 'LEGAL'),
                ('0192f0a1-0000-7000-8000-000000000007', 'DIRECTOR'),
                ('0192f0a1-0000-7000-8000-000000000008', 'DIRECTOR'),
                ('0192f0a1-0000-7000-8000-000000000009', 'ADMIN');

            UPDATE identity.role SET permissions = array_append(permissions, 'ServiceCatalog.Manage')
            WHERE code = 'ADMIN' AND NOT ('ServiceCatalog.Manage' = ANY (permissions));

            UPDATE identity.role SET permissions = array_append(permissions, 'Customer.Read')
            WHERE code IN ('ACCOUNTANT', 'CHIEF_ACCOUNTANT')
              AND NOT ('Customer.Read' = ANY (permissions));

            UPDATE identity.role SET permissions = array_append(permissions, 'Customer.Read')
            WHERE code IN ('LEGAL', 'OPERATIONS', 'OPERATIONS_LEAD')
              AND NOT ('Customer.Read' = ANY (permissions));

            UPDATE identity.role SET permissions = array_append(permissions, 'Delegation.Manage')
            WHERE code IN ('SALES_MANAGER', 'OPERATIONS_LEAD', 'CHIEF_ACCOUNTANT', 'LEGAL')
              AND NOT ('Delegation.Manage' = ANY (permissions));

            UPDATE identity.role SET permissions = array_append(permissions, 'Customer.ReadAll')
            WHERE data_scope = 'ALL' AND 'Customer.Read' = ANY (permissions)
              AND NOT ('Customer.ReadAll' = ANY (permissions));
            """);
    }

}
