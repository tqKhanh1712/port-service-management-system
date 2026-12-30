import { useQuery } from "@tanstack/react-query";
import { Alert, Button, Card, Checkbox, Flex, Typography } from "antd";

import { useSession } from "@/features/auth";
import type { ApprovalActionType, InstanceView } from "@/features/workflow";
import { showSeparateReject } from "@/features/workflow/lib/actionVisibility";
import { formatDateTime, formatDueIn } from "@/shared/lib/format";
import { http } from "@/shared/lib/http";

interface Props {
  instance: InstanceView;
  onBehalfOf: string | null;
  openNext: boolean;
  onOpenNextChange(value: boolean): void;
  onAction(action: ApprovalActionType): void;

  hideButtons?: boolean;
}

export function MyTaskCard({
  instance,
  onBehalfOf,
  openNext,
  onOpenNextChange,
  onAction,
  hideButtons,
}: Props) {
  const { me } = useSession();
  const current = instance.steps.find((step) => step.state === "CURRENT");
  const next = instance.steps.find((step) => step.state === "REMAINING");
  const due = current?.dueAt ? formatDueIn(current.dueAt) : null;
  const isDirector = me.roles.includes("DIRECTOR");
  const isFinalSignableCandidate =
    !next &&
    !current?.requiresAll &&
    isDirector &&
    ["CONTRACT", "ADDENDUM", "PAYMENT_SHEET"].includes(instance.documentType);

  const esignRequiredQuery = useQuery({
    queryKey: ["workflow-esign-check", instance.documentType, instance.documentId],
    queryFn: async () => {
      if (instance.documentType === "PAYMENT_SHEET") {
        const { data } = await http.get<{ sheet?: { requiresESign?: boolean } }>(
          `/v1/payment-sheets/${instance.documentId}`,
        );
        return data.sheet?.requiresESign ?? true;
      }
      const path =
        instance.documentType === "ADDENDUM"
          ? `/v1/addenda/${instance.documentId}`
          : `/v1/contracts/${instance.documentId}`;
      const { data } = await http.get<{ requiresESign?: boolean }>(path);
      return data.requiresESign ?? instance.documentType === "CONTRACT";
    },
    enabled: isFinalSignableCandidate,
    staleTime: 10_000,
    retry: false,
  });

  const requiresChiefOtp = instance.documentType === "PAYMENT_SHEET" && current?.order === 1;
  const requiresDirectorSign =
    isFinalSignableCandidate && (esignRequiredQuery.data ?? instance.documentType !== "ADDENDUM");
  const requiresSignOtp = requiresChiefOtp || requiresDirectorSign;

  return (
    <Card
      size="small"
      style={{ borderColor: "var(--pf-brand)" }}
      styles={{ body: { padding: "10px 16px" } }}
    >
      {due?.overdue && (
        <Alert
          type="error"
          showIcon
          style={{ marginBottom: 10 }}
          title={`Bước này đã ${due.text}.`}
        />
      )}
      <Flex justify="space-between" align="center" gap={12} wrap>
        <div style={{ minWidth: 0, flex: "1 1 320px" }}>
          <Flex align="center" gap={8} wrap>
            <Typography.Text strong style={{ color: "var(--pf-brand)" }}>
              Việc của bạn
            </Typography.Text>
            <Typography.Text type="secondary">·</Typography.Text>
            <Typography.Text>
              Bạn đang giữ bước{" "}
              <b>
                {current?.order}. {current?.name}
              </b>
              {onBehalfOf && (
                <Typography.Text type="secondary"> – thay mặt {onBehalfOf}</Typography.Text>
              )}
            </Typography.Text>
          </Flex>
          <Typography.Text type="secondary" style={{ fontSize: 12, display: "block", marginTop: 2 }}>
            {[
              due && !due.overdue ? `Hạn ${formatDateTime(current?.dueAt)} · ${due.text}` : null,
              next
                ? `Bước kế tiếp: ${next.order}. ${next.name}`
                : requiresDirectorSign
                  ? "Bước cuối – xác thực SMS để duyệt & ký đóng dấu"
                  : "Bước cuối – duyệt xong hoàn tất quy trình",
            ]
              .filter(Boolean)
              .join(" · ")}
          </Typography.Text>
        </div>
        <Flex align="center" gap={12} wrap>
          <Checkbox
            checked={openNext}
            onChange={(event) => onOpenNextChange(event.target.checked)}
          >
            <span style={{ fontSize: 12 }}>Mở hồ sơ tiếp theo</span>
          </Checkbox>
          {!hideButtons && (
            <Flex gap={8} wrap>
              <Button type="primary" onClick={() => onAction("APPROVE")}>
                {requiresSignOtp ? "Duyệt & Ký" : "Duyệt"}
              </Button>
              <Button onClick={() => onAction("REQUEST_REVISION")}>Yêu cầu sửa</Button>
              {showSeparateReject(instance) && (
                <Button danger onClick={() => onAction("REJECT")}>
                  Từ chối
                </Button>
              )}
            </Flex>
          )}
        </Flex>
      </Flex>
    </Card>
  );
}
