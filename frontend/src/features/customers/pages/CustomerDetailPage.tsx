import { issueFromError } from "../lib/relatedData";
import { useState } from "react";
import {
  Button,
  Card,
  Descriptions,
  Dropdown,
  Empty,
  List,
  Result,
  Skeleton,
  Table,
  Tabs,
  Tag,
  Tooltip,
  Typography,
} from "antd";
import {
  ArrowLeftOutlined,
  BankOutlined,
  EditOutlined,
  FileAddOutlined,
  HistoryOutlined,
  MoreOutlined,
  PlusOutlined,
} from "@ant-design/icons";
import { Link, useNavigate, useParams } from "react-router-dom";

import { usePermission, useSession } from "@/features/auth";
import { DateRangeText, DateTimeText } from "@/shared/components/data/DateText";
import { MoneyText } from "@/shared/components/data/MoneyText";
import { CustomerAvatar, CustomerBadge } from "../components/CustomerVisuals";
import "../customers.css";
import { StatusTag } from "@/shared/components/status/StatusTag";
import { errorCodeOf, errorMessage, statusOf } from "@/shared/lib/problem";

import type { Customer, CustomerContractRow, CustomerPriceListRow } from "../api/customers";
import { CustomerPaymentSheetsTab } from "../components/CustomerPaymentSheetsTab";
import { CustomerRelatedState } from "../components/CustomerRelatedState";
import { CustomerHistoryTab } from "../components/CustomerHistoryTab";
import { CustomerFormDrawer } from "../components/CustomerFormDrawer";
import { CustomerOverviewTab } from "../components/CustomerOverviewTab";
import { CustomerStatusBanner } from "../components/CustomerStatusBanner";
import { CustomerStatusModal } from "../components/CustomerStatusModal";
import { useCustomer, useCustomerContracts, useCustomerPriceLists } from "../hooks/useCustomers";
import { customerActions } from "../permissions";

function ContractsTab({ customer }: { customer: Customer }) {
  const navigate = useNavigate();
  const [page, setPage] = useState(1);
  const query = useCustomerContracts(customer.id, true, undefined, page - 1);
  if (query.isError)
    return (
      <CustomerRelatedState
        section="contracts"
        reason={issueFromError(query.error)}
        retry={() => void query.refetch()}
        loading={query.isFetching}
      />
    );
  return (
    <>
      <Table<CustomerContractRow>
        rowKey={(row) => row.contract.id}
        size="small"
        scroll={{ x: 560 }}
        loading={query.isLoading}
        dataSource={query.data?.items ?? []}
        pagination={{
          current: page,
          pageSize: 10,
          total: query.data?.total ?? 0,
          onChange: setPage,
          showSizeChanger: false,
        }}
        rowClassName="pf-clickable-row"
        onRow={(row) => ({ onClick: () => navigate(`/contracts/${row.contract.id}`) })}
        locale={{
          emptyText: <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description="Chưa có hợp đồng." />,
        }}
        columns={[
          {
            title: "Số HĐ",
            key: "number",
            render: (_, row) => <Typography.Text strong>{row.contract.number}</Typography.Text>,
          },
          {
            title: "Hiệu lực",
            key: "range",
            render: (_, row) => (
              <DateRangeText from={row.contract.effectiveFrom} to={row.contract.effectiveTo} />
            ),
          },
          {
            title: "Giá trị",
            key: "value",
            align: "right",
            render: (_, row) => (
              <MoneyText short value={row.contract.value} currency={row.contract.currency} />
            ),
          },
          {
            title: "Trạng thái",
            key: "status",
            render: (_, row) => (
              <>
                <StatusTag kind="CONTRACT" status={row.contract.status} />
                {row.workflow?.name && (
                  <div>
                    <Typography.Text type="secondary" style={{ fontSize: 12 }}>
                      Bước {row.workflow.order} · {row.workflow.name}
                    </Typography.Text>
                  </div>
                )}
              </>
            ),
          },
        ]}
      />
      {(query.data?.total ?? 0) > (query.data?.items.length ?? 0) && (
        <div style={{ marginTop: 8 }}>
          <Link to={`/contracts?customerId=${customer.id}`}>
            Xem tất cả {query.data!.total} hợp đồng
          </Link>
        </div>
      )}
    </>
  );
}

function PriceListsTab({ customer }: { customer: Customer }) {
  const navigate = useNavigate();
  const [page, setPage] = useState(1);
  const query = useCustomerPriceLists(customer.id, true, page - 1);
  const canCreate = usePermission("PriceList.Create");
  if (query.isError)
    return (
      <CustomerRelatedState
        section="priceLists"
        reason={issueFromError(query.error)}
        retry={() => void query.refetch()}
        loading={query.isFetching}
      />
    );
  return (
    <>
      {canCreate && customer.status === "ACTIVE" && (
        <div style={{ marginBottom: 12 }}>
          <Link to={`/pricing/new?scope=CUSTOMER&scopeId=${customer.id}`}>
            <Button size="small" icon={<PlusOutlined />}>
              Tạo bảng giá riêng
            </Button>
          </Link>
        </div>
      )}
      <Table<CustomerPriceListRow>
        rowKey="id"
        size="small"
        scroll={{ x: 560 }}
        loading={query.isLoading}
        dataSource={query.data?.items ?? []}
        pagination={{
          current: page,
          pageSize: 10,
          total: query.data?.total ?? 0,
          onChange: setPage,
          showSizeChanger: false,
        }}
        rowClassName="pf-clickable-row"
        onRow={(row) => ({ onClick: () => navigate(`/pricing/${row.id}`) })}
        locale={{
          emptyText: (
            <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description="Chưa có bảng giá riêng." />
          ),
        }}
        columns={[
          {
            title: "Mã BG",
            dataIndex: "code",
            render: (code: string) => <Typography.Text strong>{code}</Typography.Text>,
          },
          { title: "Nhóm dịch vụ", dataIndex: "serviceType" },
          { title: "Phiên bản", dataIndex: "listVersion", render: (v: number) => `v${v}` },
          {
            title: "Hiệu lực",
            key: "range",
            render: (_, row) => <DateRangeText from={row.validFrom} to={row.validTo} />,
          },
          {
            title: "Trạng thái",
            dataIndex: "status",
            render: (s: string) => <StatusTag kind="PRICE_LIST" status={s} />,
          },
        ]}
      />
    </>
  );
}

function ContactsTab({ customer }: { customer: Customer }) {
  if (customer.contacts.length === 0) {
    return <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description="Chưa có người liên hệ." />;
  }
  return (
    <List
      dataSource={customer.contacts}
      renderItem={(contact) => (
        <List.Item>
          <List.Item.Meta
            avatar={<CustomerAvatar name={contact.name || "LH"} />}
            title={
              <>
                {contact.name} {contact.primary && <Tag color="blue">Chính</Tag>}
              </>
            }
            description={
              <>
                {contact.role && <span>{contact.role} · </span>}
                {contact.email && <a href={`mailto:${contact.email}`}>{contact.email}</a>}
                {contact.email && contact.phone && " · "}
                {contact.phone && (
                  <a href={`tel:${contact.phone.replace(/[^\d+]/g, "")}`}>{contact.phone}</a>
                )}
              </>
            }
          />
        </List.Item>
      )}
    />
  );
}

export function CustomerDetailPage() {
  const { id } = useParams<{ id: string }>();
  const { hasPermission, me } = useSession();
  const navigate = useNavigate();
  const query = useCustomer(id);
  const [editing, setEditing] = useState(false);
  const [statusAction, setStatusAction] = useState<"suspend" | "reactivate" | null>(null);
  const contractsCount = useCustomerContracts(id, hasPermission("Contract.Read"));

  if (query.isLoading) {
    return (
      <Card>
        <Skeleton active paragraph={{ rows: 6 }} />
      </Card>
    );
  }
  if (query.isError || !query.data) {
    const notFound = statusOf(query.error) === 404 || errorCodeOf(query.error) === "CUS_NOT_FOUND";
    return (
      <Card>
        <Result
          status={notFound ? "404" : "error"}
          title={
            notFound
              ? "Không tìm thấy khách hàng hoặc bạn không có quyền xem"
              : "Không tải được thông tin khách hàng"
          }
          subTitle={notFound ? undefined : errorMessage(query.error)}
          extra={
            <Button type="primary" onClick={() => navigate("/customers")}>
              Về danh sách khách hàng
            </Button>
          }
        />
      </Card>
    );
  }

  const customer = query.data;
  const actions = customerActions(customer, hasPermission, me);
  const canCreateContract = hasPermission("Contract.Create");
  const canReadAudit = hasPermission("Audit.Read") || hasPermission("Audit.ReadAll");
  const primary = customer.contacts.find((contact) => contact.primary);

  const menuItems = [
    ...(actions.suspend ? [{ key: "suspend", label: "Tạm ngưng…", danger: true }] : []),
    ...(actions.reactivate ? [{ key: "reactivate", label: "Kích hoạt lại…" }] : []),
  ];

  const tabs = [
    {
      key: "history",
      label: "Lịch sử",
      children: <CustomerHistoryTab key={customer.id} customerId={customer.id} />,
    },
    {
      key: "overview",
      label: "Tổng quan",
      children: <CustomerOverviewTab customerId={customer.id} />,
    },
    {
      key: "info",
      label: "Thông tin",
      children: (
        <Descriptions column={{ xs: 1, md: 2 }} size="small">
          <Descriptions.Item label="Tên" span="filled">
            {customer.name}
          </Descriptions.Item>
          <Descriptions.Item label="Mã KH">{customer.code}</Descriptions.Item>
          <Descriptions.Item label="MST">
            <Typography.Text copyable>{customer.taxCode}</Typography.Text>
          </Descriptions.Item>
          <Descriptions.Item label="Địa chỉ" span="filled">
            {customer.address ?? "—"}
          </Descriptions.Item>
          <Descriptions.Item label="Người đại diện" span="filled">
            {customer.representative?.fullName
              ? `${customer.representative.fullName}${customer.representative.position ? ` – ${customer.representative.position}` : ""}`
              : "—"}
          </Descriptions.Item>
          <Descriptions.Item label="Liên hệ chính" span="filled">
            {primary
              ? [primary.name, primary.role, primary.email, primary.phone]
                  .filter(Boolean)
                  .join(" · ")
              : "—"}
          </Descriptions.Item>
          <Descriptions.Item label="Tạo lúc">
            <DateTimeText value={customer.createdAt} />
          </Descriptions.Item>
          <Descriptions.Item label="Cập nhật">
            <DateTimeText value={customer.updatedAt} />
          </Descriptions.Item>
        </Descriptions>
      ),
    },
    ...(hasPermission("Contract.Read")
      ? [
          {
            key: "contracts",
            label: `Hợp đồng${contractsCount.data ? ` (${contractsCount.data.total})` : ""}`,
            children: <ContractsTab key={customer.id} customer={customer} />,
          },
        ]
      : []),
    ...(hasPermission("PriceList.Read")
      ? [
          {
            key: "price-lists",
            label: "Bảng giá",
            children: <PriceListsTab key={customer.id} customer={customer} />,
          },
        ]
      : []),
    ...(hasPermission("PaymentSheet.Read")
      ? [
          {
            key: "payment-sheets",
            label: "Bảng thanh toán",
            children: <CustomerPaymentSheetsTab key={customer.id} customerId={customer.id} />,
          },
        ]
      : []),
    {
      key: "contacts",
      label: `Liên hệ (${customer.contacts.length})`,
      children: <ContactsTab customer={customer} />,
    },
  ];

  return (
    <div className="cus-page">
      <Link className="cus-back" to="/customers">
        <ArrowLeftOutlined /> Danh sách khách hàng
      </Link>
      <header className="cus-hero cus-detail-hero">
        <div className="cus-detail-heading">
          <CustomerAvatar name={customer.name} large />
          <div>
            <span className="cus-eyebrow">
              <BankOutlined /> HỒ SƠ KHÁCH HÀNG
            </span>
            <h1>{customer.name}</h1>
            <p>
              {customer.code} · MST {customer.taxCode}
              <CustomerBadge status={customer.status} />
            </p>
          </div>
        </div>
        <div className="cus-detail-actions">
          {canReadAudit && (
            <Link to={`/audit/CUSTOMER/${customer.id}`}>
              <Button icon={<HistoryOutlined />}>Nhật ký Audit</Button>
            </Link>
          )}
          {canCreateContract && (
            <Tooltip
              title={
                customer.status === "SUSPENDED"
                  ? "Khách hàng đang tạm ngưng – không tạo hợp đồng mới"
                  : undefined
              }
            >
              <Button
                icon={<FileAddOutlined />}
                disabled={customer.status !== "ACTIVE"}
                onClick={() => navigate(`/contracts/new?customerId=${customer.id}`)}
              >
                Tạo hợp đồng
              </Button>
            </Tooltip>
          )}
          {actions.update && (
            <Button type="primary" icon={<EditOutlined />} onClick={() => setEditing(true)}>
              Chỉnh sửa
            </Button>
          )}
          {menuItems.length > 0 && (
            <Dropdown
              menu={{
                items: menuItems,
                onClick: ({ key }) => setStatusAction(key as "suspend" | "reactivate"),
              }}
            >
              <Button icon={<MoreOutlined />} aria-label="Thêm thao tác" />
            </Dropdown>
          )}
        </div>
      </header>
      <div style={{ marginTop: 20 }}>
        <CustomerStatusBanner
          customer={customer}
          onReactivate={actions.reactivate ? () => setStatusAction("reactivate") : undefined}
        />
      </div>
      <div className="cus-detail-grid">
        <aside className="cus-profile-aside">
          <h2>Thông tin doanh nghiệp</h2>
          <dl className="cus-facts">
            <div>
              <dt>Mã khách hàng</dt>
              <dd>
                <Typography.Text copyable>{customer.code}</Typography.Text>
              </dd>
            </div>
            <div>
              <dt>Mã số thuế</dt>
              <dd>
                <Typography.Text copyable>{customer.taxCode}</Typography.Text>
              </dd>
            </div>
            <div>
              <dt>Địa chỉ</dt>
              <dd>{customer.address || "Chưa cập nhật"}</dd>
            </div>
            <div>
              <dt>Người đại diện</dt>
              <dd>{customer.representative?.fullName || "Chưa cập nhật"}</dd>
            </div>
            <div>
              <dt>Liên hệ chính</dt>
              <dd>
                {primary ? (
                  <>
                    {primary.name}
                    {primary.email && <a href={`mailto:${primary.email}`}>{primary.email}</a>}
                    {primary.phone && (
                      <a href={`tel:${primary.phone.replace(/[^\d+]/g, "")}`}>{primary.phone}</a>
                    )}
                  </>
                ) : (
                  "Chưa có liên hệ"
                )}
              </dd>
            </div>
          </dl>
        </aside>
        <Card className="cus-detail-content">
          <Tabs defaultActiveKey="overview" items={tabs} />
        </Card>
      </div>

      <CustomerFormDrawer open={editing} customer={customer} onClose={() => setEditing(false)} />
      <CustomerStatusModal
        customer={customer}
        action={statusAction}
        onClose={() => setStatusAction(null)}
      />
    </div>
  );
}
