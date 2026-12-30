import { useEffect } from "react";
import type { ReactNode } from "react";
import { Alert, Form, Input, Modal } from "antd";

export function CustomerReasonModal({
  open,
  title,
  description,
  okText,
  danger,
  minLength,
  loading,
  placeholder,
  onCancel,
  onSubmit,
}: {
  open: boolean;
  title: string;
  description: ReactNode;
  okText: string;
  danger: boolean;
  minLength: number;
  loading: boolean;
  placeholder: string;
  onCancel(): void;
  onSubmit(reason: string): void;
}) {
  const [form] = Form.useForm<{ reason: string }>();
  useEffect(() => {
    if (open) form.resetFields();
  }, [open, form]);
  return (
    <Modal
      open={open}
      title={title}
      okText={okText}
      cancelText="Đóng"
      okButtonProps={{ danger, loading }}
      cancelButtonProps={{ disabled: loading }}
      closable={!loading}
      keyboard={!loading}
      maskClosable={!loading}
      onCancel={onCancel}
      onOk={() => {
        if (!loading) form.submit();
      }}
      destroyOnHidden
    >
      <Alert
        type={danger ? "warning" : "info"}
        showIcon
        title={description}
        style={{ marginBottom: 16 }}
      />
      <Form form={form} layout="vertical" onFinish={({ reason }) => onSubmit(reason.trim())}>
        <Form.Item
          name="reason"
          label="Lý do"
          rules={[
            {
              validator: (_, value: string | undefined) => {
                const length = value?.trim().length ?? 0;
                return length >= minLength && length <= 2000
                  ? Promise.resolve()
                  : Promise.reject(
                      new Error(
                        minLength === 1
                          ? "Vui lòng nhập lý do (tối đa 2.000 ký tự)."
                          : "Lý do cần từ 10 đến 2.000 ký tự, không tính khoảng trắng đầu/cuối.",
                      ),
                    );
              },
            },
          ]}
        >
          <Input.TextArea
            rows={4}
            placeholder={placeholder}
            maxLength={2000}
            showCount
            autoFocus
            disabled={loading}
          />
        </Form.Item>
      </Form>
    </Modal>
  );
}
