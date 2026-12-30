import { useEffect } from "react";
import { App } from "antd";

import { usePermission } from "@/features/auth";
import { CustomerReasonModal } from "./CustomerReasonModal";
import { errorCodeOf, errorMessage } from "@/shared/lib/problem";

import type { Customer } from "../api/customers";
import { useChangeCustomerStatus, useCustomerContracts } from "../hooks/useCustomers";
import { MIN_SUSPEND_REASON } from "../schema";

interface Props {
  customer: Customer;
  action: "suspend" | "reactivate" | null;
  onClose(): void;
}

export function CustomerStatusModal({ customer, action, onClose }: Props) {
  const { message } = App.useApp();
  const mutation = useChangeCustomerStatus();
  const canReadContracts = usePermission("Contract.Read");
  const suspending = action === "suspend";
  const active = useCustomerContracts(customer.id, suspending && canReadContracts, "ACTIVE");
  const drafts = useCustomerContracts(customer.id, suspending && canReadContracts, "DRAFT");

  useEffect(() => {
    if (action) mutation.resetKey();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [action]);

  const counts =
    canReadContracts && active.data && drafts.data
      ? ` Hiện có ${active.data.total} hợp đồng đang hiệu lực và ${drafts.data.total} hợp đồng nháp.`
      : "";

  return (
    <CustomerReasonModal
      open={action !== null}
      title={suspending ? "Tạm ngưng khách hàng" : "Kích hoạt lại khách hàng"}
      okText={suspending ? "Tạm ngưng" : "Kích hoạt lại"}
      danger={suspending}
      minLength={suspending ? MIN_SUSPEND_REASON : 1}
      loading={mutation.isPending}
      description={
        suspending ? (
          <>
            <b>
              {customer.name} ({customer.code})
            </b>
            <ul style={{ margin: "4px 0 0", paddingInlineStart: 20 }}>
              <li>Không tạo và không gửi duyệt hợp đồng mới cho khách hàng.</li>
              <li>Hợp đồng đang hiệu lực VẪN chạy, vẫn lập bảng thanh toán.</li>
              <li>Hợp đồng nháp của khách hàng sẽ bị chặn ở bước gửi duyệt.{counts}</li>
            </ul>
          </>
        ) : (
          <>
            <b>
              {customer.name} ({customer.code})
            </b>{" "}
            có thể ký hợp đồng mới trở lại.
          </>
        )
      }
      placeholder={
        suspending
          ? "Ví dụ: Công nợ quá hạn 90 ngày, đang chờ đối soát"
          : "Ví dụ: Đã hoàn tất đối soát công nợ"
      }
      onCancel={onClose}
      onSubmit={(reason) =>
        mutation.mutate(
          { id: customer.id, action: action!, reason },
          {
            onSuccess: () => {
              message.success(
                suspending ? "Đã tạm ngưng khách hàng." : "Đã kích hoạt lại khách hàng.",
              );
              onClose();
            },
            onError: (error) => {
              if (errorCodeOf(error) === "CUS_INVALID_STATE") {
                message.warning("Trạng thái khách hàng vừa thay đổi. Đã tải lại dữ liệu.");
                onClose();
              } else {
                message.error(errorMessage(error));
              }
            },
          },
        )
      }
    />
  );
}
