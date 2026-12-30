import { useEffect, useState } from "react";
import { Alert, App, Button, Input, Modal, Space, Tag, Typography } from "antd";
import { ClockCircleOutlined, MobileOutlined, SafetyCertificateOutlined, SendOutlined } from "@ant-design/icons";
import { errorMessage } from "@/shared/lib/problem";
import { requestSigningOtp, verifySigningOtp, type OtpChallengeResponse } from "./otp";

interface Props {
  open: boolean;
  title?: string;
  description?: string;
  documentType: string;
  documentId: string;
  documentNumber?: string;
  confirmLabel?: string;
  onCancel: () => void;
  onVerified: (challengeId: string) => void | Promise<void>;
}

export function OtpSigningModal({
  open,
  title = "Xác thực OTP qua SMS trước khi ký",
  description = "Để tránh ký thay / ký ké, vui lòng xác thực bằng mã OTP 6 số gửi tới số điện thoại đăng ký của bạn.",
  documentType,
  documentId,
  documentNumber,
  confirmLabel = "Xác nhận OTP & Ký",
  onCancel,
  onVerified,
}: Props) {
  const { message } = App.useApp();
  const [challenge, setChallenge] = useState<OtpChallengeResponse | null>(null);
  const [code, setCode] = useState("");
  const [requesting, setRequesting] = useState(false);
  const [verifying, setVerifying] = useState(false);
  const [errorText, setErrorText] = useState<string | null>(null);
  const [nowMs, setNowMs] = useState(0);

  const resetState = () => {
    setChallenge(null);
    setCode("");
    setErrorText(null);
    setNowMs(0);
  };

  useEffect(() => {
    if (!open || !challenge) return;
    const timer = window.setInterval(() => {
      setNowMs(Date.now());
    }, 1000);
    return () => window.clearInterval(timer);
  }, [open, challenge]);

  const sendOtp = async () => {
    setRequesting(true);
    setErrorText(null);
    setCode("");
    try {
      const res = await requestSigningOtp(documentType, documentId, documentNumber);
      setNowMs(Date.now());
      setChallenge(res);
      message.success(`Đã gửi mã OTP 6 số tới SĐT ${res.maskedPhone}`);
    } catch (err) {
      setErrorText(errorMessage(err));
    } finally {
      setRequesting(false);
    }
  };

  const submitOtp = async () => {
    if (!challenge) return;
    const clean = code.replace(/\D/g, "");
    if (clean.length !== 6) {
      setErrorText("Vui lòng nhập đủ 6 chữ số OTP.");
      return;
    }
    setVerifying(true);
    setErrorText(null);
    try {
      const res = await verifySigningOtp(challenge.challengeId, clean);
      await onVerified(res.challengeId);
    } catch (err) {
      setErrorText(errorMessage(err));
    } finally {
      setVerifying(false);
    }
  };

  const secondsLeft = challenge
    ? Math.max(0, Math.ceil((new Date(challenge.expiresAt).getTime() - nowMs) / 1000))
    : 0;
  const expired = !!challenge && secondsLeft === 0;

  return (
    <Modal
      open={open}
      title={
        <Space>
          <SafetyCertificateOutlined style={{ color: "#1677ff" }} />
          <span>{title}</span>
        </Space>
      }
      onCancel={onCancel}
      afterClose={resetState}
      footer={null}
      destroyOnHidden
      maskClosable={false}
    >
      <Space direction="vertical" size={14} style={{ width: "100%" }}>
        <Alert type="info" showIcon icon={<MobileOutlined />} title={description} />

        {!challenge ? (
          <div style={{ textAlign: "center", padding: "12px 0" }}>
            <Button
              type="primary"
              size="large"
              icon={<SendOutlined />}
              loading={requesting}
              onClick={() => void sendOtp()}
            >
              Gửi mã OTP về số điện thoại của tôi
            </Button>
          </div>
        ) : (
          <>
            <div
              style={{
                background: "#f6ffed",
                border: "1px solid #b7eb8f",
                borderRadius: 8,
                padding: "10px 12px",
              }}
            >
              <Space direction="vertical" size={4} style={{ width: "100%" }}>
                <Typography.Text>
                  Đã gửi tin nhắn SMS chứa mã OTP tới SĐT: <strong>{challenge.maskedPhone}</strong>
                </Typography.Text>
                <Space>
                  <ClockCircleOutlined style={{ color: expired ? "#ff4d4f" : "#52c41a" }} />
                  {expired ? (
                    <Tag color="error">Mã OTP đã hết hạn</Tag>
                  ) : (
                    <Typography.Text type="secondary">
                      Hiệu lực còn lại: <strong>{secondsLeft} giây</strong> (tối đa {challenge.maxAttempts} lần nhập)
                    </Typography.Text>
                  )}
                </Space>
              </Space>
            </div>

            <div style={{ textAlign: "center" }}>
              <Typography.Paragraph style={{ marginBottom: 8 }}>
                Nhập mã OTP 6 số nhận được trên điện thoại:
              </Typography.Paragraph>
              <Input.OTP
                length={6}
                value={code}
                onChange={(val) => {
                  setCode(val);
                  if (errorText) setErrorText(null);
                }}
                disabled={verifying || expired}
              />
            </div>

            {errorText && <Alert type="error" showIcon title={errorText} />}

            <Space style={{ width: "100%", justifyContent: "space-between", marginTop: 4 }}>
              <Button
                onClick={() => void sendOtp()}
                loading={requesting}
                disabled={verifying || (!expired && secondsLeft > 90)}
              >
                Gửi lại mã OTP
              </Button>
              <Space>
                <Button onClick={onCancel} disabled={verifying}>
                  Hủy
                </Button>
                <Button
                  type="primary"
                  loading={verifying}
                  disabled={expired || code.replace(/\D/g, "").length !== 6}
                  onClick={() => void submitOtp()}
                >
                  {confirmLabel}
                </Button>
              </Space>
            </Space>
          </>
        )}

        {!challenge && errorText && <Alert type="error" showIcon title={errorText} />}

        <Typography.Text type="secondary" style={{ fontSize: 12 }}>
          Môi trường demo: mở trang hộp thư SMS trên điện thoại (cùng Wi-Fi) hoặc tab khác tại{" "}
          <code>/sms-inbox</code> để nhận tin nhắn OTP.
        </Typography.Text>
      </Space>
    </Modal>
  );
}
