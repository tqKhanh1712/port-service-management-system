import { App, Button, Checkbox, Drawer, Flex, Form, Input, InputNumber, Select } from "antd";

import { errorCodeOf, errorMessage } from "@/shared/lib/problem";

import { UOM_OPTIONS, type ServiceItem, type Uom } from "../api/catalog";
import { useCreateService, useServiceGroups, useUpdateService } from "../hooks/useCatalog";

interface Props {
  service: ServiceItem | null;
  defaultGroupCode?: string;
  onClose(): void;
}

interface Values {
  code: string;
  name: string;
  groupCode: string;
  uom: Uom;
  taxPercent: number;
  mandatoryDefault: boolean;
}

const CODE_PATTERN = /^[A-Z0-9_-]{2,40}$/;

export function ServiceDrawer({ service, defaultGroupCode, onClose }: Props) {
  const { message } = App.useApp();
  const [form] = Form.useForm<Values>();
  const groups = useServiceGroups();
  const create = useCreateService();
  const update = useUpdateService();
  const editing = service !== null;
  const saving = create.isPending || update.isPending;

  const onError = (error: unknown) => {
    const code = errorCodeOf(error);
    if (code === "PRC_SERVICE_IN_USE") {
      form.setFields([
        {
          name: "uom",
          errors: ["Đang được dùng trong bảng giá – để đổi đơn vị tính, vui lòng tạo dịch vụ mới"],
        },
      ]);
    } else if (code === "PRC_SERVICE_CODE_DUPLICATE") {
      form.setFields([{ name: "code", errors: ["Mã dịch vụ đã tồn tại"] }]);
    } else {
      message.error(errorMessage(error));
    }
  };

  const submit = (values: Values) => {
    const input = {
      code: values.code.trim().toUpperCase(),
      name: values.name.trim(),
      groupCode: values.groupCode,
      uom: values.uom,
      defaultTaxRate: Math.round(values.taxPercent * 100) / 10_000,
      mandatoryDefault: values.mandatoryDefault,
    };
    const onSuccess = () => {
      message.success(editing ? `Đã cập nhật ${input.code}` : `Đã thêm dịch vụ ${input.code}`);
      onClose();
    };
    if (service) update.mutate({ id: service.id, input }, { onSuccess, onError });
    else create.mutate(input, { onSuccess, onError });
  };

  return (
    <Drawer
      open
      size={560}
      title={editing ? `Sửa dịch vụ ${service.code}` : "Thêm dịch vụ"}
      onClose={onClose}
      destroyOnHidden
      footer={
        <Flex justify="flex-end" gap={8}>
          <Button onClick={onClose}>Hủy</Button>
          <Button type="primary" loading={saving} onClick={() => form.submit()}>
            Lưu
          </Button>
        </Flex>
      }
    >
      <Form<Values>
        form={form}
        layout="vertical"
        onFinish={submit}
        initialValues={{
          code: service?.code ?? "",
          name: service?.name ?? "",
          groupCode: service?.groupCode ?? defaultGroupCode,
          uom: service?.uom,
          taxPercent: service ? Math.round(service.defaultTaxRate * 10_000) / 100 : 8,
          mandatoryDefault: service?.mandatoryDefault ?? false,
        }}
      >
        <Form.Item
          name="code"
          label="Mã dịch vụ"
          normalize={(value: string) => value?.toUpperCase().replace(/\s/g, "")}
          rules={[
            { required: true, message: "Nhập mã dịch vụ" },
            {
              pattern: CODE_PATTERN,
              message: "Chỉ dùng chữ hoa, số, '_' hoặc '-' (2–40 ký tự)",
            },
          ]}
        >
          <Input disabled={editing} placeholder="VD: STO-OOG-DAY" maxLength={40} />
        </Form.Item>
        <Form.Item
          name="name"
          label="Tên"
          rules={[{ required: true, whitespace: true, message: "Nhập tên dịch vụ" }]}
        >
          <Input maxLength={255} placeholder="VD: Lưu bãi hàng quá khổ/ngày" />
        </Form.Item>
        <Form.Item
          name="groupCode"
          label="Nhóm"
          rules={[{ required: true, message: "Chọn nhóm dịch vụ" }]}
        >
          <Select
            disabled={editing}
            loading={groups.isLoading}
            options={(groups.data ?? []).map((group) => ({ value: group.code, label: group.name }))}
            placeholder="Chọn nhóm dịch vụ"
          />
        </Form.Item>
        <Form.Item
          name="uom"
          label="Đơn vị tính"
          rules={[{ required: true, message: "Chọn đơn vị tính" }]}
        >
          <Select options={UOM_OPTIONS} placeholder="Chọn đơn vị tính" />
        </Form.Item>
        <Form.Item
          name="taxPercent"
          label="Thuế suất"
          rules={[{ required: true, message: "Nhập thuế suất" }]}
        >
          <InputNumber min={0} max={99.99} precision={2} suffix="%" style={{ width: 160 }} />
        </Form.Item>
        <Form.Item name="mandatoryDefault" valuePropName="checked">
          <Checkbox>Bắt buộc mặc định (bảng thanh toán phải có dòng này)</Checkbox>
        </Form.Item>
      </Form>
    </Drawer>
  );
}
