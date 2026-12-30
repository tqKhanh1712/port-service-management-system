import { useMemo } from "react";
import { useQuery } from "@tanstack/react-query";
import { Alert, App, Badge, Button, Card, Empty, Select, Space, Tag, Typography } from "antd";
import { CopyOutlined, MessageOutlined, MobileOutlined, ReloadOutlined, WifiOutlined } from "@ant-design/icons";
import { useSearchParams } from "react-router-dom";
import { fetchSimulatorSmsInbox } from "./otp";

function extractOtp(body: string): string | null {
  const labeled = body.match(/(?:la|là|OTP)\s*:\s*(\d{6})\b/i);
  if (labeled) return labeled[1];
  const matches = body.match(/\b\d{6}\b/g);
  return matches && matches.length > 0 ? matches[matches.length - 1] : null;
}

function formatTime(iso: string): string {
  try {
    return new Date(iso).toLocaleString("vi-VN", {
      hour: "2-digit",
      minute: "2-digit",
      second: "2-digit",
      day: "2-digit",
      month: "2-digit",
    });
  } catch {
    return iso;
  }
}

export function SmsInboxPage() {
  const { message } = App.useApp();
  const [params, setParams] = useSearchParams();
  const selectedPhone = params.get("phone") ?? "";

  const inboxQuery = useQuery({
    queryKey: ["sms-simulator-inbox", selectedPhone],
    queryFn: () => fetchSimulatorSmsInbox(selectedPhone || undefined),
    refetchInterval: 2000,
    retry: false,
  });

  const data = inboxQuery.data ?? null;
  const loading = inboxQuery.isFetching;
  const error = inboxQuery.isError
    ? "Không kết nối được máy chủ PortFlow. Hãy đảm bảo điện thoại và máy tính đang cùng 1 mạng Wi-Fi."
    : null;
  const lastUpdated = inboxQuery.dataUpdatedAt
    ? new Date(inboxQuery.dataUpdatedAt).toLocaleTimeString("vi-VN")
    : "";

  const phoneOptions = useMemo(() => {
    const base = [{ value: "", label: "Tất cả số điện thoại" }];
    for (const d of data?.directory ?? []) {
      base.push({
        value: d.phoneNumber,
        label: `${d.phoneNumber} · ${d.fullName} (${d.username})`,
      });
    }
    return base;
  }, [data?.directory]);

  const copyOtp = async (otp: string) => {
    try {
      await navigator.clipboard.writeText(otp);
      message.success(`Đã sao chép mã OTP: ${otp}`);
    } catch {
      message.info(`Mã OTP: ${otp}`);
    }
  };

  return (
    <div
      style={{
        minHeight: "100vh",
        background: "linear-gradient(180deg, #0f172a 0%, #1e293b 100%)",
        padding: "16px 12px 32px",
        display: "flex",
        justifyContent: "center",
        alignItems: "flex-start",
      }}
    >
      <div
        style={{
          width: "100%",
          maxWidth: 440,
          background: "#f8fafc",
          borderRadius: 28,
          overflow: "hidden",
          boxShadow: "0 20px 50px rgba(0, 0, 0, 0.45)",
          border: "6px solid #0b1220",
        }}
      >
        {/* Thanh trạng thái điện thoại */}
        <div
          style={{
            background: "#0f2942",
            color: "#fff",
            padding: "14px 18px 16px",
          }}
        >
          <div
            style={{
              display: "flex",
              justifyContent: "space-between",
              alignItems: "center",
              fontSize: 12,
              opacity: 0.85,
              marginBottom: 8,
            }}
          >
            <Space size={6}>
              <MobileOutlined />
              <span>PortFlow SMS</span>
            </Space>
            <Space size={6}>
              <WifiOutlined />
              <span>{lastUpdated || "--:--:--"}</span>
            </Space>
          </div>
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center" }}>
            <Space>
              <MessageOutlined style={{ fontSize: 20 }} />
              <div>
                <div style={{ fontWeight: 700, fontSize: 16, lineHeight: 1.2 }}>Hộp thư Tin nhắn</div>
                <div style={{ fontSize: 11, opacity: 0.8 }}>
                  <Badge status="processing" color="#52c41a" /> Tự động nhận OTP mỗi 2 giây
                </div>
              </div>
            </Space>
            <Button
              size="small"
              ghost
              icon={<ReloadOutlined />}
              loading={loading}
              onClick={() => void inboxQuery.refetch()}
            >
              Tải lại
            </Button>
          </div>
        </div>

        {/* Bộ chọn số điện thoại */}
        <div style={{ padding: "12px 14px", background: "#fff", borderBottom: "1px solid #e2e8f0" }}>
          <Typography.Text type="secondary" style={{ fontSize: 12, display: "block", marginBottom: 4 }}>
            Số điện thoại đang theo dõi:
          </Typography.Text>
          <Select
            style={{ width: "100%" }}
            value={selectedPhone}
            options={phoneOptions}
            onChange={(val) => setParams(val ? { phone: val } : {}, { replace: true })}
          />
        </div>

        {/* Danh sách tin nhắn SMS */}
        <div style={{ padding: 14, minHeight: 460, maxHeight: "70vh", overflowY: "auto" }}>
          {error && <Alert type="error" showIcon title={error} style={{ marginBottom: 12 }} />}

          {!data?.messages.length ? (
            <Empty
              style={{ marginTop: 70 }}
              description={
                <span style={{ color: "#64748b" }}>
                  Chưa có tin nhắn OTP nào.
                  <br />
                  Bấm <strong>Ký</strong> trên máy tính để gửi mã OTP về đây.
                </span>
              }
            />
          ) : (
            <Space direction="vertical" size={12} style={{ width: "100%" }}>
              {data.messages.map((item, idx) => {
                const otp = extractOtp(item.body);
                const isLatest = idx === 0;
                return (
                  <Card
                    key={item.id}
                    size="small"
                    style={{
                      borderRadius: 14,
                      borderColor: isLatest ? "#1677ff" : "#e2e8f0",
                      background: isLatest ? "#f0f7ff" : "#ffffff",
                    }}
                  >
                    <div
                      style={{
                        display: "flex",
                        justifyContent: "space-between",
                        alignItems: "center",
                        marginBottom: 6,
                      }}
                    >
                      <Space size={6}>
                        <Tag color="blue" style={{ margin: 0, fontWeight: 600 }}>
                          {item.sender}
                        </Tag>
                        {isLatest && <Tag color="green">Mới nhất</Tag>}
                      </Space>
                      <Typography.Text type="secondary" style={{ fontSize: 11 }}>
                        {formatTime(item.createdAt)}
                      </Typography.Text>
                    </div>

                    <Typography.Text type="secondary" style={{ fontSize: 12, display: "block", marginBottom: 6 }}>
                      Tới: <strong>{item.recipientName}</strong> ({item.phoneNumber})
                    </Typography.Text>

                    <Typography.Paragraph style={{ marginBottom: otp ? 10 : 0, fontSize: 13 }}>
                      {item.body}
                    </Typography.Paragraph>

                    {otp && (
                      <div
                        style={{
                          display: "flex",
                          justifyContent: "space-between",
                          alignItems: "center",
                          background: "#ffffff",
                          border: "1px dashed #1677ff",
                          borderRadius: 10,
                          padding: "8px 12px",
                        }}
                      >
                        <div>
                          <div style={{ fontSize: 11, color: "#64748b" }}>Mã xác thực OTP</div>
                          <div
                            style={{
                              fontSize: 24,
                              fontWeight: 800,
                              letterSpacing: 4,
                              color: "#0f2942",
                              fontFamily: "monospace",
                            }}
                          >
                            {otp}
                          </div>
                        </div>
                        <Button
                          type="primary"
                          size="small"
                          icon={<CopyOutlined />}
                          onClick={() => void copyOtp(otp)}
                        >
                          Sao chép
                        </Button>
                      </div>
                    )}
                  </Card>
                );
              })}
            </Space>
          )}
        </div>
      </div>
    </div>
  );
}
