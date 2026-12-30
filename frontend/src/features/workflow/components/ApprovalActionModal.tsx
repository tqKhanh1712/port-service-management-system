import { useEffect, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Alert, App, Form, Input, Modal, Typography } from "antd";

import { useSession } from "@/features/auth";
import { OtpSigningModal, SIGNING_OTP_HEADER } from "@/features/esign";
import { markDocumentNotificationsRead } from "@/features/notifications/api/notifications";
import { useConflictModal } from "@/shared/components/feedback/useConflictModal";
import { http } from "@/shared/lib/http";
import { errorCodeOf, errorMessage, isConflict } from "@/shared/lib/problem";

import type { ActionResponse, ApprovalActionType, InstanceView } from "../api/workflow";
import { useActingOnBehalfOf, useApprovalAction } from "../hooks/useWorkflow";

interface Props {
  instance: InstanceView;
  action: ApprovalActionType | null;
  onClose(): void;
  onDone?(result: ActionResponse): void;

  invalidate?: readonly (readonly unknown[])[];
}

const TITLES: Record<ApprovalActionType, string> = {
  APPROVE: "Duyệt hồ sơ",
  REQUEST_REVISION: "Yêu cầu sửa",
  REJECT: "Từ chối hồ sơ",
};

const OK_TEXT: Record<ApprovalActionType, string> = {
  APPROVE: "Duyệt",
  REQUEST_REVISION: "Gửi yêu cầu sửa",
  REJECT: "Từ chối",
};

function sendESignEndpoint(documentType: string, documentId: string): string | null {
  if (documentType === "CONTRACT") return `/v1/contracts/${documentId}/send-esign`;
  if (documentType === "ADDENDUM") return `/v1/addenda/${documentId}/send-esign`;
  if (documentType === "PAYMENT_SHEET") return `/v1/payment-sheets/${documentId}/send-esign`;
  return null;
}

export function ApprovalActionModal({ instance, action, onClose, onDone, invalidate }: Props) {
  const { me } = useSession();
  const { message } = App.useApp();
  const cache = useQueryClient();
  const [form] = Form.useForm<{ comment?: string }>();
  const mutation = useApprovalAction(invalidate);
  const showConflict = useConflictModal();
  const onBehalfOf = useActingOnBehalfOf(instance);
  const [pendingOtp, setPendingOtp] = useState<{
    action: ApprovalActionType;
    stepId: string;
    comment: string;
  } | null>(null);

  const current = instance.steps.find((step) => step.state === "CURRENT");
  const next = instance.steps.find((step) => step.state === "REMAINING");
  const commentRequired = action !== null && action !== "APPROVE";
  const isDirector = me.roles.includes("DIRECTOR");
  const isFinalSignableCandidate =
    action === "APPROVE" &&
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
  });

  const requiresChiefOtp =
    action === "APPROVE" &&
    instance.documentType === "PAYMENT_SHEET" &&
    current?.order === 1;

  const requiresDirectorSign =
    isFinalSignableCandidate &&
    (esignRequiredQuery.data ?? instance.documentType !== "ADDENDUM");

  const requiresSignOtp = requiresChiefOtp || requiresDirectorSign;

  useEffect(() => {
    if (action) {
      form.resetFields();
      mutation.resetKey();
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [action]);

  if (!action || !current?.id) return null;

  const activeOtp =
    pendingOtp && pendingOtp.action === action && pendingOtp.stepId === current.id
      ? pendingOtp
      : null;

  const consequence = (() => {
    if (action === "APPROVE") {
      if (current.requiresAll)
        return "Bước này cần tất cả người được giao cùng duyệt – ý kiến của bạn sẽ được ghi nhận.";
      if (requiresChiefOtp)
        return (
          <>
            Kế toán trưởng sẽ xác thực mã SMS để ký duyệt chịu trách nhiệm số liệu (chữ ký cá nhân
            tích xanh trên PDF) và chuyển sang bước <b>{next?.name ?? "tiếp theo"}</b>.
          </>
        );
      if (requiresDirectorSign)
        return "Đây là bước phê duyệt cuối — sau khi xác thực mã SMS, hệ thống sẽ hoàn tất phê duyệt và ký điện tử đóng dấu mộc công ty.";
      return next ? (
        <>
          Hồ sơ chuyển sang bước <b>{next.name}</b>.
        </>
      ) : (
        "Đây là bước cuối – hồ sơ sẽ được duyệt."
      );
    }
    if (action === "REQUEST_REVISION") {
      return (
        <>
          Hồ sơ trả về <b>{instance.submitter.fullName ?? "người gửi"}</b> để sửa rồi gửi lại.
        </>
      );
    }
    if (current.onReject === "TERMINATE") {
      return (
        <>
          Hồ sơ <b>kết thúc</b>, không gửi lại được (muốn làm lại phải tạo hồ sơ mới).
        </>
      );
    }
    if (current.onReject === "BACK_TO_SUBMITTER") {
      return (
        <>
          Hồ sơ trả về <b>{instance.submitter.fullName ?? "người gửi"}</b> để sửa.
        </>
      );
    }
    return "Tùy cấu hình bước: hồ sơ kết thúc hoặc trả về người gửi để sửa.";
  })();

  const invalidateAfterSign = () => {
    void cache.invalidateQueries({ queryKey: ["signing"] });
    void cache.invalidateQueries({ queryKey: ["contracts"] });
    void cache.invalidateQueries({ queryKey: ["contract"] });
    void cache.invalidateQueries({ queryKey: ["addendum"] });
    void cache.invalidateQueries({ queryKey: ["billing"] });
    void cache.invalidateQueries({ queryKey: ["payment-sheet"] });
    void cache.invalidateQueries({ queryKey: ["esign-documents"] });
  };

  const executeMutation = (comment: string | undefined, otpChallengeId?: string) => {
    mutation.mutate(
      {
        instanceId: instance.id,
        stepId: current.id!,
        action,
        comment,
        expectedVersion: instance.version,
        otpChallengeId,
      },
      {
        onSuccess: (result) => {
          setPendingOtp(null);
          void markDocumentNotificationsRead(instance.documentId, () => {
            void cache.invalidateQueries({ queryKey: ["notifications"] });
          });
          message.success(
            action === "APPROVE"
              ? result.status === "APPROVED"
                ? "Đã phê duyệt — hồ sơ đã hoàn tất quy trình duyệt."
                : result.currentStep
                  ? `Đã phê duyệt — chuyển sang bước ${result.currentStep.name}.`
                  : "Đã ghi nhận ý kiến phê duyệt của bạn."
              : action === "REJECT"
                ? "Đã từ chối hồ sơ."
                : "Đã gửi yêu cầu chỉnh sửa.",
          );
          onClose();
          onDone?.(result);
        },
        onError: (error) => {
          setPendingOtp(null);
          if (isConflict(error)) {
            onClose();
            showConflict(error, () => undefined);
          } else if (errorCodeOf(error) === "WF_COMMENT_REQUIRED") {
            form.setFields([{ name: "comment", errors: [errorMessage(error)] }]);
          } else {
            message.error(errorMessage(error));
          }
        },
      },
    );
  };

  const executeDirectorApproveAndSign = async (comment: string | undefined, challengeId: string) => {
    try {
      const result = await mutation.mutateAsync({
        instanceId: instance.id,
        stepId: current.id!,
        action: "APPROVE",
        comment,
        expectedVersion: instance.version,
      });
      const endpoint = sendESignEndpoint(instance.documentType, instance.documentId);
      if (result.status === "APPROVED" && endpoint) {
        try {
          await http.post(endpoint, null, {
            headers: {
              "Idempotency-Key": crypto.randomUUID(),
              [SIGNING_OTP_HEADER]: challengeId,
            },
          });
          invalidateAfterSign();
          message.success("Đã duyệt và gửi ký điện tử — dấu mộc sẽ hoàn tất trong giây lát.");
        } catch (signError) {
          invalidateAfterSign();
          message.warning(
            `Đã phê duyệt hồ sơ, nhưng gửi ký chưa hoàn tất (${errorMessage(signError)}). Bạn có thể bấm Ký điện tử lại tại trang chi tiết.`,
          );
        }
      } else {
        message.success("Đã phê duyệt hồ sơ.");
      }
      setPendingOtp(null);
      void markDocumentNotificationsRead(instance.documentId, () => {
        void cache.invalidateQueries({ queryKey: ["notifications"] });
      });
      onClose();
      onDone?.(result);
    } catch (error) {
      setPendingOtp(null);
      if (isConflict(error)) {
        onClose();
        showConflict(error, () => undefined);
      } else if (errorCodeOf(error) === "WF_COMMENT_REQUIRED") {
        form.setFields([{ name: "comment", errors: [errorMessage(error)] }]);
      } else {
        message.error(errorMessage(error));
      }
    }
  };

  const submit = (values: { comment?: string }) => {
    const trimmed = values.comment?.trim();
    if (requiresSignOtp) {
      setPendingOtp({ action, stepId: current.id!, comment: trimmed ?? "" });
      return;
    }
    executeMutation(trimmed);
  };

  return (
    <>
      <Modal
        open={activeOtp === null}
        title={requiresSignOtp ? "Duyệt & Ký hồ sơ" : TITLES[action]}
        okText={requiresSignOtp ? "Duyệt & Ký" : OK_TEXT[action]}
        okButtonProps={{
          danger: action === "REJECT",
          loading: mutation.isPending || (isFinalSignableCandidate && esignRequiredQuery.isLoading),
        }}
        cancelText="Đóng"
        onCancel={onClose}
        onOk={() => form.submit()}
        destroyOnHidden
      >
        <Typography.Paragraph style={{ marginBottom: 8 }}>
          {instance.document.number ?? "Hồ sơ"} · bước <b>{current.name}</b>
          {onBehalfOf && <Typography.Text type="secondary"> – thay mặt {onBehalfOf}</Typography.Text>}
        </Typography.Paragraph>
        <Alert
          type={action === "REJECT" ? "warning" : action === "APPROVE" ? "info" : "warning"}
          showIcon
          title={consequence}
          style={{ marginBottom: 16 }}
        />
        <Form form={form} layout="vertical" onFinish={submit}>
          <Form.Item
            name="comment"
            label={commentRequired ? "Nhận xét (bắt buộc)" : "Nhận xét (tùy chọn)"}
            rules={
              commentRequired
                ? [{ required: true, whitespace: true, message: "Vui lòng nhập nhận xét" }]
                : []
            }
          >
            <Input.TextArea
              rows={4}
              maxLength={2000}
              showCount
              autoFocus
              placeholder={
                commentRequired
                  ? "Ghi rõ nội dung cần chỉnh sửa hoặc lý do từ chối"
                  : "VD: Đồng ý phê duyệt"
              }
            />
          </Form.Item>
        </Form>
      </Modal>
      {requiresSignOtp && (
        <OtpSigningModal
          open={activeOtp !== null}
          documentType={instance.documentType}
          documentId={instance.documentId}
          title={
            requiresChiefOtp
              ? "Xác thực mã SMS — Kế toán trưởng duyệt & ký"
              : "Xác thực mã SMS — Ban Giám đốc duyệt & ký"
          }
          confirmLabel="Xác nhận & Ký"
          onCancel={() => setPendingOtp(null)}
          onVerified={async (challengeId) => {
            if (requiresDirectorSign) {
              await executeDirectorApproveAndSign(activeOtp?.comment || undefined, challengeId);
            } else {
              executeMutation(activeOtp?.comment || undefined, challengeId);
            }
          }}
        />
      )}
    </>
  );
}
