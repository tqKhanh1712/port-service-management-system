import { useCallback, useEffect, useRef, useState } from "react";
import {
  Alert,
  App,
  Button,
  Card,
  Dropdown,
  Flex,
  Skeleton,
  Tabs,
  Tag,
  type MenuProps,
} from "antd";
import { HistoryOutlined, MoreOutlined, SafetyCertificateOutlined } from "@ant-design/icons";
import { Link, useParams } from "react-router-dom";

import {
  fromInstanceHistory,
  HistoryTimeline,
  useWorkflowOfDocument,
  WorkflowProgressCard,
} from "@/features/workflow";
import { usePermission, useSession } from "@/features/auth";
import { OtpSigningModal, SIGNING_OTP_HEADER, SigningStatusSideCard } from "@/features/esign";
import { ReasonModal } from "@/shared/components/feedback/ReasonModal";
import { DocumentHeader } from "@/shared/components/document/DocumentHeader";
import { DocumentLayout } from "@/shared/components/document/DocumentLayout";
import { SigningTag, StatusTag } from "@/shared/components/status/StatusTag";
import { idempotencyHeader, useIdempotentMutation } from "@/shared/hooks/useIdempotentMutation";
import { daysFromToday, formatDate, formatDateTime } from "@/shared/lib/format";
import { http } from "@/shared/lib/http";
import { errorMessage } from "@/shared/lib/problem";

import { fetchAddendumPdf, type AddendumResponse } from "../api/addenda";
import type { AttachmentRef, ContractResponse } from "../api/contracts";
import { fetchSignedOrDocumentPdf } from "../api/pdf";
import { AddendumChangesView } from "../components/AddendumChangesView";
import { AttachmentsPanel } from "../components/AttachmentsPanel";
import { AddendumDrawer } from "../components/AddendumDrawer";
import { InlinePdfReviewPanel } from "../components/InlinePdfReviewPanel";
import { PdfPreviewButton } from "../components/PdfPreviewButton";
import { LoadErrorResult } from "../components/NotFoundResult";
import {
  useAddendum,
  useCancelAddendum,
  useInvalidateAddendum,
  useSubmitAddendum,
} from "../hooks/useAddenda";
import { useContract, useServices } from "../hooks/useContracts";
import { contractKeys } from "../hooks/queryKeys";
import { addendumActions } from "../lib/addendumActions";
import { fromAddendum } from "../lib/addendumPayload";
import { ADDENDUM_TYPES } from "../lib/labels";

export function AddendumDetailPage() {
  const { id } = useParams();
  const addendum = useAddendum(id);
  const contract = useContract(addendum.data?.contractId);
  if (addendum.isLoading || (addendum.data && contract.isLoading))
    return <Skeleton active paragraph={{ rows: 8 }} />;
  if (addendum.isError || !addendum.data) {
    return (
      <LoadErrorResult
        error={addendum.error}
        backTo="/contracts"
        backLabel="Về danh sách hợp đồng"
      />
    );
  }
  if (contract.isError || !contract.data) {
    return (
      <LoadErrorResult
        error={contract.error}
        backTo="/contracts"
        backLabel="Về danh sách hợp đồng"
      />
    );
  }
  return (
    <AddendumDetail key={addendum.data.id} addendum={addendum.data} contract={contract.data} />
  );
}

function AddendumDetail({
  addendum,
  contract,
}: {
  addendum: AddendumResponse;
  contract: ContractResponse;
}) {
  const { message, modal } = App.useApp();
  const { me } = useSession();
  const isDirector = me.roles.includes("DIRECTOR");
  const actions = addendumActions(addendum);
  const auditRead = usePermission("Audit.Read");
  const auditReadAll = usePermission("Audit.ReadAll");
  const services = useServices();
  const loadAddendumPdf = useCallback(
    () =>
      fetchSignedOrDocumentPdf("ADDENDUM", addendum.id, addendum.signingState, () =>
        fetchAddendumPdf(addendum.id),
      ),
    [addendum.id, addendum.signingState],
  );
  const workflow = useWorkflowOfDocument("ADDENDUM", addendum.id);
  const submit = useSubmitAddendum();
  const cancel = useCancelAddendum();
  const invalidate = useInvalidateAddendum();
  const [uploadedFiles, setUploadedFiles] = useState<AttachmentRef[]>([]);
  const [uploading, setUploading] = useState(false);
  const [editOpen, setEditOpen] = useState(false);
  const [cancelOpen, setCancelOpen] = useState(false);
  const [signOtpOpen, setSignOtpOpen] = useState(false);
  const sendESign = useIdempotentMutation(
    (otpChallengeId: string, key) =>
      http.post(`/v1/addenda/${addendum.id}/send-esign`, null, {
        headers: {
          ...idempotencyHeader(key).headers,
          [SIGNING_OTP_HEADER]: otpChallengeId,
        },
      }),
    {
      onSuccess: () => {
        setSignOtpOpen(false);
        message.success("Đã xác thực OTP và gửi ký điện tử phụ lục. Dấu mộc sẽ hoàn tất trong giây lát.");
        invalidate(addendum.id, contract.id);
      },
      onError: (error) => message.error(errorMessage(error)),
    },
  );
  useEffect(() => {
    if (addendum.signingState !== "IN_PROGRESS") return;
    const timer = window.setInterval(() => invalidate(addendum.id, contract.id), 3000);
    return () => window.clearInterval(timer);
  }, [addendum.id, addendum.signingState, contract.id, invalidate]);
  const canDirectorSign =
    isDirector &&
    addendum.status === "APPROVED" &&
    !!addendum.requiresESign &&
    (addendum.signingState === "PENDING" || addendum.signingState === "FAILED");
  const meta = ADDENDUM_TYPES[addendum.type];
  const history = workflow.data?.history ?? [];
  const lastDecision = [...history]
    .reverse()
    .find((item) => item.action === "REQUEST_REVISION" || item.action === "REJECT");

  const doSubmit = () =>
    modal.confirm({
      title: `${addendum.status === "REVISION_REQUESTED" ? "Gửi lại" : "Gửi duyệt"} ${addendum.number}?`,
      okText: "Gửi duyệt",
      cancelText: "Đóng",
      onOk: async () => {
        submit.reset();
        try {
          const response = await submit.mutateAsync(addendum.id);
          const holder = response.workflow.currentStep?.assignees
            .map((person) => person.fullName)
            .join(", ");
          message.success(
            holder ? `Đã gửi duyệt, đang chờ ${holder}` : "Đã gửi duyệt",
          );
        } catch (error) {
          message.error(errorMessage(error));
        } finally {
          invalidate(addendum.id, contract.id);
        }
      },
    });

  const appliedToastRef = useRef<string | null>(null);
  useEffect(() => {
    if (addendum.status !== "APPLIED") return;
    const key = `${addendum.id}:${addendum.appliedAt ?? ""}`;
    if (appliedToastRef.current === key) return;
    appliedToastRef.current = key;
    message.success({
      content: `Phụ lục đã áp dụng lúc ${formatDateTime(addendum.appliedAt)}.`,
      duration: 1.5,
    });
  }, [addendum.appliedAt, addendum.id, addendum.status, message]);

  const banner = (() => {
    switch (addendum.status) {
      case "APPROVED": {
        const days = daysFromToday(addendum.effectiveFrom);
        return (
          <Alert
            type="info"
            showIcon
            title={
              days > 0
                ? `Đã duyệt – dự kiến áp dụng từ ${formatDate(addendum.effectiveFrom)} (${days} ngày nữa).`
                : `Đã đến ngày hiệu lực ${formatDate(addendum.effectiveFrom)}, đang chờ hệ thống áp dụng. Nếu kéo dài, cần kiểm tra xử lý đồng bộ.`
            }
          />
        );
      }
      case "APPLIED":
        return null;
      case "REVISION_REQUESTED":
        return (
          <Alert
            type="warning"
            showIcon
            title={
              lastDecision
                ? `${lastDecision.user.fullName ?? "Người duyệt"} yêu cầu sửa (${lastDecision.stepName})`
                : "Phụ lục được trả về để sửa."
            }
            description={lastDecision?.comment ? `“${lastDecision.comment}”` : undefined}
          />
        );
      case "REJECTED":
        return (
          <Alert
            type="error"
            showIcon
            title="Phụ lục đã bị từ chối."
            description={lastDecision?.comment ? `“${lastDecision.comment}”` : undefined}
          />
        );
      case "CANCELLED":
        return <Alert type="info" showIcon title={`Đã hủy. Lý do: ${addendum.cancelReason ?? "—"}`} />;
      default:
        return null;
    }
  })();

  const menu: MenuProps["items"] = actions.includes("CANCEL")
    ? [{ key: "cancel", label: "Hủy phụ lục", danger: true, onClick: () => setCancelOpen(true) }]
    : [];

  return (
    <>
      <DocumentHeader
        backTo={{
          path: `/contracts/${contract.id}?tab=addenda`,
          label: `${contract.number} · ${contract.customerName ?? ""}`,
        }}
        title={addendum.number}
        tags={
          <>
            <Tag color={meta.color}>{meta.label}</Tag>
            <StatusTag
              kind="ADDENDUM"
              status={addendum.status === "SUBMITTED" ? "UNDER_REVIEW" : addendum.status}
            />
            {addendum.requiresESign && addendum.signingState && (
              <SigningTag state={addendum.signingState} />
            )}
          </>
        }
        subtitle={`Hiệu lực từ ${formatDate(addendum.effectiveFrom)} · lần gửi ${addendum.revision}`}
        actions={
          <>
            {canDirectorSign && (
              <Button
                type="primary"
                icon={<SafetyCertificateOutlined />}
                loading={sendESign.isPending}
                onClick={() => {
                  if (sendESign.isSuccess) sendESign.resetKey();
                  setSignOtpOpen(true);
                }}
              >
                Ký điện tử
              </Button>
            )}
            {actions.includes("SUBMIT") && (
              <Button
                type="primary"
                onClick={doSubmit}
                loading={submit.isPending}
                disabled={uploading}
              >
                {addendum.status === "REVISION_REQUESTED" ? "Gửi lại" : "Gửi duyệt"}
              </Button>
            )}
            {actions.includes("UPDATE") && <Button onClick={() => setEditOpen(true)}>Sửa</Button>}
            {addendum.status === "APPLIED" && (
              <Link to={`/contracts/${contract.id}?tab=terms&at=${addendum.effectiveFrom}`}>
                <Button>Xem điều khoản tại ngày</Button>
              </Link>
            )}
            <PdfPreviewButton load={loadAddendumPdf} />
            {(auditRead || auditReadAll) && (
              <Link to={`/audit/ADDENDUM/${addendum.id}`}>
                <Button icon={<HistoryOutlined />}>Nhật ký Audit</Button>
              </Link>
            )}
            {menu.length > 0 && (
              <Dropdown menu={{ items: menu }} trigger={["click"]}>
                <Button icon={<MoreOutlined />} aria-label="Thêm thao tác">
                  Thêm
                </Button>
              </Dropdown>
            )}
          </>
        }
      />
      {banner && <div style={{ marginBottom: 16 }}>{banner}</div>}
      {addendum.submitBlock && (
        <Alert type="warning" showIcon title={addendum.submitBlock.detail} style={{ marginBottom: 16 }} />
      )}
      <DocumentLayout
        main={
          <Card size="small">
            <Tabs
              items={[
                {
                  key: "document",
                  label: "Xem PDF & Ghi chú",
                  children: (
                    <InlinePdfReviewPanel
                      documentType="ADDENDUM"
                      documentId={addendum.id}
                      documentNumber={addendum.number}
                      loadPdf={loadAddendumPdf}
                      requiresESign={addendum.requiresESign}
                      versionKey={addendum.signingState}
                      allowCommenting={addendum.status !== "CANCELLED"}
                    />
                  ),
                },
                {
                  key: "changes",
                  label: "Nội dung",
                  children: (
                    <AddendumChangesView
                      draft={fromAddendum(addendum)}
                      contract={contract}
                      catalog={services.data}
                      applied={addendum.status === "APPLIED"}
                      historical
                    />
                  ),
                },
                {
                  key: "files",
                  label: "Tệp đính kèm",
                  children: (
                    <>
                      <AttachmentsPanel
                        entityType="ADDENDUM"
                        entityId={addendum.id}
                        documentNumber={addendum.number}
                        attachments={[
                          ...new Map(
                            [...uploadedFiles, ...(addendum.attachments ?? [])].map((file) => [
                              file.id,
                              file,
                            ]),
                          ).values(),
                        ]}
                        canUpload={actions.includes("UPLOAD_ATTACHMENT") && !submit.isPending}
                        onBusyChange={setUploading}
                        onUploaded={(file) => {
                          setUploadedFiles((files) => [...files, file]);
                          invalidate(addendum.id, contract.id);
                        }}
                        onDeleted={(deletedId) => {
                          setUploadedFiles((files) => files.filter((f) => f.id !== deletedId));
                          invalidate(addendum.id, contract.id);
                        }}
                      />
                    </>
                  ),
                },
                {
                  key: "history",
                  label: "Lịch sử",
                  children: <HistoryTimeline entries={fromInstanceHistory(history)} />,
                },
              ]}
            />
          </Card>
        }
        side={
          <Flex vertical gap={16}>
            <WorkflowProgressCard
              documentType="ADDENDUM"
              documentId={addendum.id}
              invalidate={[
                contractKeys.addendum(addendum.id),
                contractKeys.detail(contract.id),
                contractKeys.addenda(contract.id),
              ]}
            />
            {addendum.requiresESign && (
              <SigningStatusSideCard
                documentType="ADDENDUM"
                documentId={addendum.id}
                workflowStatus={addendum.status === "APPLIED" ? "APPROVED" : addendum.status}
                alwaysShow
              />
            )}
          </Flex>
        }
      />
      {editOpen && (
        <AddendumDrawer
          contract={contract}
          addendum={addendum}
          open={editOpen}
          onClose={() => setEditOpen(false)}
        />
      )}
      <ReasonModal
        open={cancelOpen}
        title={`Hủy phụ lục ${addendum.number}`}
        danger
        okText="Hủy phụ lục"
        loading={cancel.isPending}
        description="Nếu đang duyệt, quy trình duyệt sẽ dừng. Không thể hủy riêng phụ lục đã duyệt hoặc đã áp dụng."
        onCancel={() => setCancelOpen(false)}
        onSubmit={async (reason) => {
          cancel.reset();
          try {
            await cancel.mutateAsync({ id: addendum.id, reason });
            message.success("Đã hủy phụ lục");
            setCancelOpen(false);
          } catch (error) {
            message.error(errorMessage(error));
          } finally {
            invalidate(addendum.id, contract.id);
          }
        }}
      />
      <OtpSigningModal
        open={signOtpOpen}
        documentType="ADDENDUM"
        documentId={addendum.id}
        documentNumber={addendum.number}
        title="Ban Giám đốc xác thực OTP để ký điện tử Phụ lục"
        description="Xác thực bằng mã OTP 6 số gửi về số điện thoại của Ban Giám đốc để ký điện tử và đóng dấu mộc lên Phụ lục."
        confirmLabel="Xác nhận OTP & Ký phụ lục"
        onCancel={() => setSignOtpOpen(false)}
        onVerified={async (challengeId) => {
          await sendESign.mutateAsync(challengeId);
        }}
      />
    </>
  );
}
