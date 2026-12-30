import {
  BarChartOutlined,
  ClockCircleOutlined,
  FileDoneOutlined,
  FileTextOutlined,
  LockOutlined,
  PlusOutlined,
  ReloadOutlined,
  SyncOutlined,
} from "@ant-design/icons";
import {
  Alert,
  Badge,
  Button,
  Card,
  Col,
  Empty,
  Row,
  Space,
  Statistic,
  Table,
  Tag,
  Typography,
} from "antd";
import { Link } from "react-router-dom";
import { useSession } from "@/features/auth";
import { PageHeader } from "@/shared/components/page/PageHeader";
import { formatDate } from "@/shared/lib/format";
import { useActiveContracts, useVolumePeriods } from "../hooks/useVolume";

export function VolumeOperationsDashboard() {
  const { me } = useSession();
  const isLead = me.roles.includes("OPERATIONS_LEAD");
  const periodsQuery = useVolumePeriods();
  const contractsQuery = useActiveContracts();

  const periods = periodsQuery.data ?? [];
  const contracts = contractsQuery.data ?? [];

  const openPeriods = periods.filter((p) => p.status === "OPEN");
  const reopenedPeriods = periods.filter((p) => p.status === "REOPENED");
  const lockedPeriods = periods.filter((p) => p.status === "LOCKED");

  const contractMap = contracts.reduce<Record<string, string>>((acc, item) => {
    acc[item.contractId] = item.contractNumber;
    return acc;
  }, {});

  const customerMap = contracts.reduce<Record<string, string>>((acc, item) => {
    acc[item.customerId] = item.customerName;
    return acc;
  }, {});

  function greeting(hour: number): string {
    if (hour < 11) return "Chào buổi sáng";
    if (hour < 14) return "Chào buổi trưa";
    if (hour < 18) return "Chào buổi chiều";
    return "Chào buổi tối";
  }

  return (
    <>
      <PageHeader
        title={`${greeting(new Date().getHours())}, ${me.fullName}`}
        subtitle={`Phòng Khai thác cảng · ${isLead ? "Trưởng phòng Khai thác" : "Nhân viên Khai thác"}`}
        extra={
          <Space>
            <Button
              icon={<ReloadOutlined spin={periodsQuery.isFetching} />}
              onClick={() => {
                void periodsQuery.refetch();
                void contractsQuery.refetch();
              }}
            >
              Làm mới
            </Button>
            <Link to="/volume/periods/new">
              <Button type="primary" icon={<PlusOutlined />}>
                Tạo kỳ sản lượng mới
              </Button>
            </Link>
          </Space>
        }
      />

      {/* Thẻ tóm tắt chỉ số nghiệp vụ Khai thác */}
      <Row gutter={[16, 16]} align="stretch" style={{ marginBottom: 16 }}>
        <Col xs={24} sm={12} md={6} style={{ display: "flex" }}>
          <Card size="small" hoverable style={{ width: "100%", height: "100%" }}>
            <Statistic
              title="Kỳ đang mở (Cần ghi nhận)"
              value={openPeriods.length}
              styles={{ content: { color: "#1890ff" } }}
              prefix={<ClockCircleOutlined />}
              suffix="kỳ"
            />
            <Typography.Text type="secondary" style={{ fontSize: 12 }}>
              Đang tiếp nhận sản lượng &amp; đối soát
            </Typography.Text>
          </Card>
        </Col>

        <Col xs={24} sm={12} md={6} style={{ display: "flex" }}>
          <Card size="small" hoverable style={{ width: "100%", height: "100%" }}>
            <Statistic
              title="Kỳ đã mở lại (Cần bổ sung)"
              value={reopenedPeriods.length}
              styles={{ content: { color: "#fa8c16" } }}
              prefix={<SyncOutlined />}
              suffix="kỳ"
            />
            <Typography.Text type="secondary" style={{ fontSize: 12 }}>
              Cần kiểm tra lại sai lệch
            </Typography.Text>
          </Card>
        </Col>

        <Col xs={24} sm={12} md={6} style={{ display: "flex" }}>
          <Card size="small" hoverable style={{ width: "100%", height: "100%" }}>
            <Statistic
              title="Kỳ đã khóa (Đã chốt xong)"
              value={lockedPeriods.length}
              styles={{ content: { color: "#52c41a" } }}
              prefix={<LockOutlined />}
              suffix="kỳ"
            />
            <Typography.Text type="secondary" style={{ fontSize: 12 }}>
              Sẵn sàng chuyển sang Tính cước (Billing)
            </Typography.Text>
          </Card>
        </Col>

        <Col xs={24} sm={12} md={6} style={{ display: "flex" }}>
          <Card size="small" hoverable style={{ width: "100%", height: "100%" }}>
            <Statistic
              title="Hợp đồng dịch vụ hiệu lực"
              value={contracts.length}
              styles={{ content: { color: "#722ed1" } }}
              prefix={<FileTextOutlined />}
              suffix="HĐ"
            />
            <Typography.Text type="secondary" style={{ fontSize: 12 }}>
              Đang khai thác tại cầu cảng &amp; bãi
            </Typography.Text>
          </Card>
        </Col>
      </Row>

      {/* Nhiệm vụ ưu tiên của phòng Khai thác */}
      <Card
        size="small"
        title={
          <Space>
            <FileDoneOutlined style={{ color: "#1890ff" }} />
            <span>Nhiệm vụ &amp; Kỳ sản lượng cần xử lý</span>
          </Space>
        }
        extra={
          <Link to="/volume">
            <Typography.Link>Xem toàn bộ danh sách kỳ →</Typography.Link>
          </Link>
        }
        style={{ marginBottom: 16 }}
      >
        {isLead ? (
          <Alert
            type="warning"
            showIcon
            style={{ marginBottom: 16 }}
            title="Thẩm quyền Trưởng phòng Khai thác"
            description="Các kỳ đã hoàn tất đối soát số liệu sản lượng cần Trưởng phòng kiểm tra tổng hợp và thực hiện bấm 'Khóa & Ký xác nhận' để bàn giao số liệu chốt cho phòng Kế toán."
          />
        ) : (
          <Alert
            type="info"
            showIcon
            style={{ marginBottom: 16 }}
            title="Nhiệm vụ Nhân viên Khai thác"
            description="Theo dõi các lượt tàu/hàng cập cảng, ghi nhận sản lượng xếp dỡ container và dịch vụ bãi, tải lên biên bản nghiệm thu (PDF/CSV) và xác nhận đối soát với khách hàng."
          />
        )}

        <Table
          rowKey="id"
          loading={periodsQuery.isLoading}
          dataSource={periods.filter((p) => p.status === "OPEN" || p.status === "REOPENED")}
          pagination={{ pageSize: 5 }}
          locale={{
            emptyText: (
              <Empty
                image={Empty.PRESENTED_IMAGE_SIMPLE}
                description="Hiện tại không có kỳ sản lượng nào cần xử lý."
              />
            ),
          }}
          columns={[
            {
              title: "Khoảng thời gian kỳ",
              render: (_, row) => (
                <Typography.Text strong>
                  {formatDate(row.periodFrom)} – {formatDate(row.periodTo)}
                </Typography.Text>
              ),
            },
            {
              title: "Hợp đồng áp dụng",
              render: (_, row) => (
                <div>
                  <Typography.Text strong>{contractMap[row.contractId] ?? row.contractId}</Typography.Text>
                  <div>
                    <Typography.Text type="secondary" style={{ fontSize: 12 }}>
                      {customerMap[row.customerId] ?? ""}
                    </Typography.Text>
                  </div>
                </div>
              ),
            },
            {
              title: "Trạng thái",
              dataIndex: "status",
              render: (status) => (
                <Tag color={status === "REOPENED" ? "orange" : "blue"}>
                  {status === "REOPENED" ? "Đã mở lại (Cần sửa)" : "Đang mở (Chờ đối soát)"}
                </Tag>
              ),
            },
            {
              title: "Lần khóa",
              dataIndex: "lockSeq",
              render: (seq) => <Badge count={seq} showZero style={{ backgroundColor: "#8c8c8c" }} />,
            },
            {
              title: "Thao tác",
              render: (_, row) => (
                <Space>
                  <Link to={`/volume/periods/${row.id}`}>
                    <Button size="small" type="primary">
                      {isLead ? "Kiểm tra & Khóa kỳ" : "Ghi nhận sản lượng"}
                    </Button>
                  </Link>
                </Space>
              ),
            },
          ]}
        />
      </Card>

      {/* Lối tắt nghiệp vụ nhanh */}
      <Row gutter={[16, 16]} align="stretch">
        <Col xs={24} md={12} style={{ display: "flex" }}>
          <Card title="Lối tắt thao tác nhanh" size="small" style={{ width: "100%", height: "100%" }}>
            <Space direction="vertical" style={{ width: "100%" }}>
              <Link to="/volume/periods/new">
                <Button block type="dashed" icon={<PlusOutlined />} style={{ textAlign: "left" }}>
                  Tạo kỳ sản lượng mới (Từ form hoặc đọc tự động từ file PDF)
                </Button>
              </Link>
              <Link to="/volume/contracts">
                <Button block type="dashed" icon={<FileTextOutlined />} style={{ textAlign: "left" }}>
                  Tra cứu danh mục Hợp đồng khai thác đang hiệu lực
                </Button>
              </Link>
              <Link to="/volume">
                <Button block type="dashed" icon={<BarChartOutlined />} style={{ textAlign: "left" }}>
                  Xem bảng kê tổng hợp toàn bộ các kỳ sản lượng
                </Button>
              </Link>
            </Space>
          </Card>
        </Col>

        <Col xs={24} md={12} style={{ display: "flex" }}>
          <Card title="Quy tắc nghiệp vụ Khai thác (F06)" size="small" style={{ width: "100%", height: "100%" }}>
            <ul style={{ margin: 0, paddingInlineStart: 20, color: "#595959", fontSize: 13 }}>
              <li>
                <b>Kỳ sản lượng:</b> Ghi nhận theo khoảng thời gian (thường theo tháng) tương ứng với từng hợp đồng đang ACTIVE.
              </li>
              <li>
                <b>Ghi nhận dữ liệu:</b> Nhập từng dòng hoặc nạp hàng loạt từ file Excel/CSV biên bản giao nhận cảng.
              </li>
              <li>
                <b>Chốt khóa kỳ:</b> Chỉ Trưởng phòng Khai thác mới có quyền Khóa kỳ sau khi đối soát xong. Kỳ đã khóa sẽ được chuyển sang bộ phận Billing tính tiền.
              </li>
              <li>
                <b>Mở lại kỳ:</b> Bắt buộc phải có lý do giải trình cụ thể và kỳ chưa bị bộ phận Billing đưa vào thanh toán.
              </li>
            </ul>
          </Card>
        </Col>
      </Row>
    </>
  );
}
