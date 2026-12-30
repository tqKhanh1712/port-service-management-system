import { useEffect, useState } from "react";
import {
  Button,
  Drawer,
  Empty,
  Grid,
  Input,
  Pagination,
  Result,
  Segmented,
  Skeleton,
  Table,
  Tooltip,
  Typography,
} from "antd";
import {
  ArrowRightOutlined,
  BankOutlined,
  CheckCircleOutlined,
  EnvironmentOutlined,
  EyeOutlined,
  PauseCircleOutlined,
  PlusOutlined,
  ReloadOutlined,
  SafetyCertificateOutlined,
  SearchOutlined,
  TeamOutlined,
} from "@ant-design/icons";
import { Link } from "react-router-dom";

import { Can, useSession } from "@/features/auth";
import { DateText } from "@/shared/components/data/DateText";
import { useListQuery } from "@/shared/hooks/useListQuery";
import { errorMessage } from "@/shared/lib/problem";
import type { CustomerListItem } from "../api/customers";
import { CustomerFormDrawer } from "../components/CustomerFormDrawer";
import { CustomerAvatar, CustomerBadge } from "../components/CustomerVisuals";
import { useCustomer, useCustomers } from "../hooks/useCustomers";
import "../customers.css";

type Filters = { q?: string; status?: string };

function QuickView({ id, onClose }: { id?: string; onClose(): void }) {
  const query = useCustomer(id);
  const customer = query.data;
  const primary = customer?.contacts.find((contact) => contact.primary);
  return (
    <Drawer
      open={!!id}
      onClose={onClose}
      title="Xem nhanh khách hàng"
      size={420}
      rootClassName="cus-drawer"
      destroyOnHidden
    >
      {query.isLoading ? (
        <Skeleton active />
      ) : query.isError ? (
        <Result
          status="error"
          title="Không tải được thông tin"
          extra={<Button onClick={() => void query.refetch()}>Thử lại</Button>}
        />
      ) : (
        customer && (
          <>
            <div className="cus-preview-intro">
              <CustomerAvatar name={customer.name} large />
              <CustomerBadge status={customer.status} />
              <h2>{customer.name}</h2>
              <span>{customer.code}</span>
            </div>
            <dl className="cus-facts">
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
                      {primary.phone && (
                        <a href={`tel:${primary.phone.replace(/[^\d+]/g, "")}`}>{primary.phone}</a>
                      )}
                      {primary.email && <a href={`mailto:${primary.email}`}>{primary.email}</a>}
                    </>
                  ) : (
                    "Chưa có liên hệ"
                  )}
                </dd>
              </div>
              <div>
                <dt>Ngày tạo</dt>
                <dd>
                  <DateText value={customer.createdAt} />
                </dd>
              </div>
            </dl>
            <Link to={`/customers/${customer.id}`}>
              <Button type="primary" block size="large" icon={<ArrowRightOutlined />}>
                Xem hồ sơ chi tiết
              </Button>
            </Link>
          </>
        )
      )}
    </Drawer>
  );
}

export function CustomerListPage() {
  const { me } = useSession();
  const screens = Grid.useBreakpoint();
  const list = useListQuery<Filters>(["q", "status"]);
  const [search, setSearch] = useState(list.filters.q ?? "");
  const [creating, setCreating] = useState(false);
  const [previewId, setPreviewId] = useState<string>();
  useEffect(() => {
    if ((list.filters.q ?? "") === search) return;
    const timer = setTimeout(() => list.setFilters({ q: search || undefined }), 300);
    return () => clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [search]);
  const all = useCustomers({ page: 0, size: 1 });
  const active = useCustomers({ page: 0, size: 1, status: "ACTIVE" });
  const suspended = useCustomers({ page: 0, size: 1, status: "SUSPENDED" });
  const query = useCustomers({
    q: list.filters.q,
    status: list.filters.status,
    page: list.page - 1,
    size: list.size,
  });
  const scopeLabel =
    me.dataScope === "ALL"
      ? "Phạm vi: Toàn công ty"
      : `Phạm vi: ${me.department?.name ?? "Phòng của bạn"}`;
  const clear = () => {
    setSearch("");
    list.clearFilters();
  };
  const stats = [
    {
      label: "Tổng khách hàng",
      note: "Trong phạm vi quản lý",
      status: "",
      query: all,
      icon: <TeamOutlined />,
      tone: "blue",
    },
    {
      label: "Đang hoạt động",
      note: "Sẵn sàng giao dịch",
      status: "ACTIVE",
      query: active,
      icon: <CheckCircleOutlined />,
      tone: "green",
    },
    {
      label: "Đang tạm ngưng",
      note: "Cần theo dõi trạng thái",
      status: "SUSPENDED",
      query: suspended,
      icon: <PauseCircleOutlined />,
      tone: "amber",
    },
  ];
  const empty = (
    <Empty
      image={Empty.PRESENTED_IMAGE_SIMPLE}
      description={
        list.hasFilters
          ? `Không tìm thấy khách hàng phù hợp.${/\d{10}/.test((list.filters.q ?? "").replace(/[\s.]/g, "")) ? " Khách hàng có thể thuộc phòng khác." : ""}`
          : "Chưa có khách hàng. Hãy thêm hồ sơ đầu tiên."
      }
    >
      {list.hasFilters && <Button onClick={clear}>Xóa bộ lọc</Button>}
    </Empty>
  );
  const total = query.data?.total ?? 0;
  const refresh = () => {
    [query, all, active, suspended].forEach((item) => void item.refetch());
  };

  return (
    <div className="cus-page">
      <header className="cus-hero">
        <div className="cus-hero-copy">
          <span className="cus-eyebrow">
            <BankOutlined /> QUẢN LÝ KHÁCH HÀNG
          </span>
          <h1>
            Khách hàng<span className="cus-title-dot">.</span>
          </h1>
          <p>Mỗi kết nối, một cơ hội hợp tác.</p>
          <span className="cus-scope">
            <SafetyCertificateOutlined /> {scopeLabel}
          </span>
        </div>
        <div className="cus-hero-action">
          <Can permission="Customer.Create">
            <Button
              type="primary"
              size="large"
              icon={<PlusOutlined />}
              onClick={() => setCreating(true)}
            >
              Thêm khách hàng
            </Button>
          </Can>
          <span>Quản lý tập trung · Kết nối lâu dài</span>
        </div>
      </header>

      <section className="cus-stats" aria-label="Thống kê khách hàng">
        {stats.map((stat) => (
          <button
            key={stat.status}
            type="button"
            className={`cus-stat cus-stat--${stat.tone} ${(list.filters.status ?? "") === stat.status ? "is-selected" : ""}`}
            aria-pressed={(list.filters.status ?? "") === stat.status}
            onClick={() => list.setFilters({ status: stat.status || undefined })}
          >
            <span className="cus-stat-icon">{stat.icon}</span>
            <span className="cus-stat-copy">
              <span>{stat.label}</span>
              <strong>
                {stat.query.isError
                  ? "—"
                  : (stat.query.data?.total?.toLocaleString("vi-VN") ?? "…")}
              </strong>
              <small>{stat.query.isError ? "Chưa tải được · Bấm làm mới" : stat.note}</small>
            </span>
            <ArrowRightOutlined className="cus-stat-arrow" />
          </button>
        ))}
      </section>

      <section className="cus-directory" aria-label="Danh sách khách hàng">
        <div className="cus-section-heading">
          <div>
            <h2>
              Danh sách khách hàng{" "}
              <span className="cus-count">{query.data ? total.toLocaleString("vi-VN") : "…"}</span>
            </h2>
            <p>Thông tin doanh nghiệp và trạng thái hợp tác.</p>
          </div>
          <Tooltip title="Làm mới dữ liệu">
            <Button
              aria-label="Làm mới danh sách"
              icon={<ReloadOutlined spin={query.isFetching} />}
              onClick={refresh}
            />
          </Tooltip>
        </div>
        <div className="cus-toolbar">
          <Input
            allowClear
            prefix={<SearchOutlined />}
            placeholder="Tìm theo tên, mã KH hoặc mã số thuế…"
            value={search}
            onChange={(event) => setSearch(event.target.value)}
            aria-label="Tìm khách hàng"
          />
          <Segmented
            options={[
              { label: "Tất cả", value: "" },
              { label: "Hoạt động", value: "ACTIVE" },
              { label: "Tạm ngưng", value: "SUSPENDED" },
            ]}
            value={list.filters.status ?? ""}
            onChange={(value) => list.setFilters({ status: value || undefined })}
          />
          {list.hasFilters && (
            <Button type="link" onClick={clear}>
              Xóa lọc
            </Button>
          )}
        </div>
        {query.isError ? (
          <Result
            status="error"
            title="Không tải được danh sách khách hàng"
            subTitle={errorMessage(query.error)}
            extra={<Button onClick={() => void query.refetch()}>Thử lại</Button>}
          />
        ) : screens.md === false ? (
          <div className="cus-mobile-list">
            {query.isLoading ? (
              <Skeleton active />
            ) : !query.data?.items.length ? (
              empty
            ) : (
              query.data.items.map((item) => (
                <article key={item.id} className="cus-mobile-card">
                  <div className="cus-company">
                    <CustomerAvatar name={item.name} />
                    <div>
                      <Link to={`/customers/${item.id}`}>{item.name}</Link>
                      <span>{item.code}</span>
                    </div>
                  </div>
                  <div className="cus-mobile-meta">
                    <CustomerBadge status={item.status} />
                    <span>MST {item.taxCode}</span>
                  </div>
                  <p>
                    <EnvironmentOutlined /> {item.address || "Chưa cập nhật địa chỉ"}
                  </p>
                  <Button block icon={<EyeOutlined />} onClick={() => setPreviewId(item.id)}>
                    Xem nhanh
                  </Button>
                </article>
              ))
            )}
          </div>
        ) : (
          <Table<CustomerListItem>
            rowKey="id"
            loading={query.isLoading}
            dataSource={query.data?.items ?? []}
            locale={{ emptyText: empty }}
            pagination={false}
            scroll={{ x: 780 }}
            columns={[
              {
                title: "KHÁCH HÀNG",
                key: "name",
                render: (_, item) => (
                  <div className="cus-company">
                    <CustomerAvatar name={item.name} />
                    <div>
                      <Link to={`/customers/${item.id}`}>{item.name}</Link>
                      <span>
                        {item.code} <i>·</i> {item.address || "Chưa cập nhật địa chỉ"}
                      </span>
                    </div>
                  </div>
                ),
              },
              {
                title: "MÃ SỐ THUẾ",
                dataIndex: "taxCode",
                width: 165,
                render: (value: string) => (
                  <Typography.Text
                    className="cus-tax"
                    copyable={{ text: value, tooltips: ["Sao chép", "Đã chép"] }}
                  >
                    {value}
                  </Typography.Text>
                ),
              },
              {
                title: "TRẠNG THÁI",
                dataIndex: "status",
                width: 150,
                render: (value: string) => <CustomerBadge status={value} />,
              },
              ...(screens.xl
                ? [
                    {
                      title: "NGÀY TẠO",
                      dataIndex: "createdAt",
                      width: 125,
                      render: (value: string) => <DateText value={value} />,
                    },
                  ]
                : []),
              {
                title: "",
                key: "actions",
                width: 55,
                render: (_, item) => (
                  <Tooltip title="Xem nhanh">
                    <Button
                      type="text"
                      aria-label={`Xem nhanh ${item.code}`}
                      icon={<EyeOutlined />}
                      onClick={() => setPreviewId(item.id)}
                    />
                  </Tooltip>
                ),
              },
            ]}
          />
        )}
        {query.data && !query.isError && (
          <div className="cus-list-footer">
            <span>
              {total
                ? `Hiển thị ${(list.page - 1) * list.size + 1}–${Math.min(list.page * list.size, total)} trong ${total.toLocaleString("vi-VN")} khách hàng`
                : "0 khách hàng"}
            </span>
            <Pagination
              current={list.page}
              pageSize={list.size}
              total={total}
              onChange={list.setPage}
              showSizeChanger={total > 20}
              size="small"
            />
          </div>
        )}
      </section>
      <div className="cus-bottom-note">
        <SafetyCertificateOutlined /> Dữ liệu được hiển thị theo quyền truy cập của bạn.
      </div>
      <QuickView id={previewId} onClose={() => setPreviewId(undefined)} />
      <CustomerFormDrawer open={creating} onClose={() => setCreating(false)} />
    </div>
  );
}
