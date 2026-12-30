import { Alert, Card, Input, Space, Table, Tag, Typography } from "antd";
import { useState } from "react";
import { Link } from "react-router-dom";
import { PageHeader } from "@/shared/components/page/PageHeader";
import { formatDate } from "@/shared/lib/format";
import { useActiveContracts } from "../hooks/useVolume";

export function VolumeContractLookupPage() {
  const [search, setSearch] = useState("");
  const contracts = useActiveContracts();

  const filtered = (contracts.data ?? []).filter((item) => {
    if (!search.trim()) return true;
    const q = search.toLowerCase();
    return (
      item.contractNumber.toLowerCase().includes(q) ||
      item.customerName.toLowerCase().includes(q)
    );
  });

  return (
    <>
      <PageHeader
        title="Tra cứu Hợp đồng Khai thác"
        subtitle="Thông tin hợp đồng dịch vụ đang có hiệu lực để phục vụ kiểm tra điều kiện khai thác và đối soát sản lượng cảng."
      />

      <Alert
        type="info"
        showIcon
        style={{ marginBottom: 16 }}
        title="Dành cho Phòng Khai thác"
        description="Danh sách hợp đồng dịch vụ cảng đang có hiệu lực, đồng bộ trực tiếp từ phân hệ Hợp đồng để phục vụ đối chiếu sản lượng. Các thông tin giá trị tài chính và điều khoản thanh toán nội bộ của Phòng Kinh doanh được ẩn theo phân quyền."
      />

      <Card style={{ marginBottom: 16 }}>
        <Space wrap align="center">
          <Typography.Text strong>Tìm kiếm:</Typography.Text>
          <Input.Search
            placeholder="Tìm theo số HĐ, tên khách hàng..."
            allowClear
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            style={{ width: 320 }}
          />
        </Space>
      </Card>

      <Card title={`Danh sách hợp đồng hiệu lực (${filtered.length})`} loading={contracts.isLoading}>
        <Table
          rowKey="contractId"
          dataSource={filtered}
          pagination={{ pageSize: 10 }}
          locale={{ emptyText: "Không có hợp đồng hiệu lực" }}
          columns={[
            {
              title: "Số HĐ",
              dataIndex: "contractNumber",
              render: (text) => <Typography.Text strong>{text}</Typography.Text>,
            },
            {
              title: "Khách hàng",
              dataIndex: "customerName",
            },
            {
              title: "Hiệu lực từ",
              dataIndex: "effectiveFrom",
              render: (v: string) => formatDate(v),
            },
            {
              title: "Hiệu lực đến",
              dataIndex: "effectiveTo",
              render: (v: string) => formatDate(v),
            },
            {
              title: "Trạng thái",
              render: () => <Tag color="green">Đang hiệu lực</Tag>,
            },
            {
              title: "Thao tác",
              render: (_, row) => (
                <Link to={`/volume/periods/new?contractId=${row.contractId}`}>
                  <Typography.Link>Tạo kỳ sản lượng</Typography.Link>
                </Link>
              ),
            },
          ]}
        />
      </Card>
    </>
  );
}
