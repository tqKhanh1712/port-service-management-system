import { useCallback, useEffect, useState } from "react";
import {
  App,
  Button,
  Card,
  Descriptions,
  Dropdown,
  Flex,
  Input,
  Modal,
  Skeleton,
  Tabs,
  Typography,
  type MenuProps,
} from "antd";
import { HistoryOutlined, MoreOutlined, SafetyCertificateOutlined } from "@ant-design/icons";
import { Link, useNavigate, useParams, useSearchParams } from "react-router-dom";

import { usePermission, useSession } from "@/features/auth";
import { OtpSigningModal, SIGNING_OTP_HEADER } from "@/features/esign";
import { HistoryTimeline, WorkflowProgressCard } from "@/features/workflow";
import { DateText, DateTimeText } from "@/shared/components/data/DateText";
import { MoneyText } from "@/shared/components/data/MoneyText";
import { ProblemAlert } from "@/shared/components/feedback/ProblemAlert";
import { ReasonModal } from "@/shared/components/feedback/ReasonModal";
import { DocumentHeader } from "@/shared/components/document/DocumentHeader";
import { DocumentLayout } from "@/shared/components/document/DocumentLayout";
import { SigningTag, StatusTag } from "@/shared/components/status/StatusTag";
import { idempotencyHeader, useIdempotentMutation } from "@/shared/hooks/useIdempotentMutation";
import { daysFromToday, formatDateRange } from "@/shared/lib/format";
import { http } from "@/shared/lib/http";
import { errorCodeOf, errorMessage } from "@/shared/lib/problem";

import type { AddendumType } from "../api/addenda";
import { fetchContractPdf, type ContractResponse } from "../api/contracts";
import { fetchSignedOrDocumentPdf } from "../api/pdf";
import { AddendaTab } from "../components/AddendaTab";
import { AddendumDrawer } from "../components/AddendumDrawer";
import { AttachmentsPanel } from "../components/AttachmentsPanel";
import { ContractStatusBanner } from "../components/ContractStatusBanner";
import { InlinePdfReviewPanel } from "../components/InlinePdfReviewPanel";
import { PdfPreviewButton } from "../components/PdfPreviewButton";
import { LoadErrorResult } from "../components/NotFoundResult";
import { ServicesTable } from "../components/ServicesTable";
import { TermsAtDate } from "../components/TermsAtDate";
import { VersionsTab } from "../components/VersionsTab";
import { useAddenda } from "../hooks/useAddenda";
import {
  useCancelContract,
  useCloneContract,
  useContract,
  useContractHistory,
  useCustomerOption,
  useDeleteContract,
  useInvalidateContract,
  usePatchTitle,
  useServiceGroups,
  useServices,
  useSubmitContract,
} from "../hooks/useContracts";
import { contractKeys } from "../hooks/queryKeys";
import { toTimeline } from "../lib/history";
import { paymentMethodLabel } from "../lib/labels";

export function ContractDetailPage() {
  const { id } = useParams();
  const query = useContract(id);
  if (query.isLoading) return <Skeleton active paragraph={{ rows: 10 }} />;
  if (query.isError || !query.data) {
    return (
      <LoadErrorResult error={query.error} backTo="/contracts" backLabel="Về danh sách hợp đồng" />
    );
  }
  return <ContractDetail key={query.data.id} contract={query.data} />;
}

function ContractDetail({ contract }: { contract: ContractResponse }) {
  const { message, modal } = App.useApp();
  const { me } = useSession();
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const isDirector = me.roles.includes("DIRECTOR");
  const canReadCustomer = usePermission("Customer.Read");
  const canReadSigning = usePermission("ESign.Read");
  const auditRead = usePermission("Audit.Read");
  const auditReadAll = usePermission("Audit.ReadAll");
  const history = useContractHistory(contract.id);
  const addenda = useAddenda(contract.id);
  const services = useServices();
  const groups = useServiceGroups();
  const invalidate = useInvalidateContract();
  const submit = useSubmitContract();
  const cancel = useCancelContract();
  const clone = useCloneContract();
  const remove = useDeleteContract();
  const patchTitle = usePatchTitle();
  const needsCustomerStatus =
    contract.customerStatus === undefined &&
    (contract.status === "DRAFT" || contract.status === "REVISION_REQUESTED");
  const customer = useCustomerOption(contract.customerId, needsCustomerStatus && canReadCustomer);
  const customerStatus = contract.customerStatus ?? customer.data?.status;

  const [uploading, setUploading] = useState(false);
  const [cancelOpen, setCancelOpen] = useState(false);
  const [titleOpen, setTitleOpen] = useState(false);
  const [newTitle, setNewTitle] = useState(contract.title);
  const [addendumType, setAddendumType] = useState<AddendumType | undefined>();
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [signOtpOpen, setSignOtpOpen] = useState(false);

  const sendESign = useIdempotentMutation(
    (otpChallengeId: string, key) =>
      http.post(`/v1/contracts/${contract.id}/send-esign`, null, {
        headers: {
          ...idempotencyHeader(key).headers,
          [SIGNING_OTP_HEADER]: otpChallengeId,
        },
      }),
    {
      onSuccess: () => {
        setSignOtpOpen(false);
        message.success("Đã xác thực OTP và gửi ký điện tử. Dấu mộc sẽ hoàn tất trong giây lát.");
        invalidate(contract.id);
      },
      onError: (error) => message.error(errorMessage(error)),
    },
  );

  useEffect(() => {
    if (contract.signingState !== "IN_PROGRESS") return;
    const timer = window.setInterval(() => invalidate(contract.id), 3000);
    return () => window.clearInterval(timer);
  }, [contract.id, contract.signingState, invalidate]);

  const canDirectorSign =
    isDirector &&
    contract.status === "APPROVED" &&
    contract.requiresESign &&
    (contract.signingState === "PENDING" || contract.signingState === "FAILED");

  const can = (action: ContractResponse["allowedActions"][number]) =>
    contract.allowedActions.includes(action);
  const tab = params.get("tab") ?? "document";
  const historyItems = history.data ?? [];
  const loadContractPdf = useCallback(
    () =>
      fetchSignedOrDocumentPdf("CONTRACT", contract.id, contract.signingState, () =>
        fetchContractPdf(contract.id),
      ),
    [contract.id, contract.signingState],
  );

  const openAddendum = (type?: AddendumType) => {
    setAddendumType(type);
    setDrawerOpen(true);
  };

  const doSubmit = () => {
    modal.confirm({
      title: `Gửi duyệt hợp đồng ${contract.number}?`,
      content: "Hợp đồng sẽ chuyển tới người duyệt bước đầu. Trong lúc duyệt không sửa được.",
      okText: "Gửi duyệt",
      cancelText: "Đóng",
      onOk: async () => {
        submit.reset();
        try {
          const response = await submit.mutateAsync(contract.id);
          const holder = response.workflow.currentStep?.assignees
            .map((person) => person.fullName)
            .join(", ");
          message.success(
            holder ? `Đã gửi duyệt, đang chờ ${holder}` : "Đã gửi duyệt",
          );
        } catch (error) {
          message.error(errorMessage(error));
          if (errorCodeOf(error) === "CTR_ATTACHMENT_REQUIRED") {
            setParams({ tab: "files" });
          }
        }
      },
    });
  };

  const doClone = () =>
    modal.confirm({
      title: "Nhân bản thành hợp đồng mới?",
      content:
        "Hợp đồng mới ở trạng thái Nháp, số mới, giữ liên kết tới hợp đồng này (CTR-04). Tệp đính kèm không được chép.",
      okText: "Nhân bản",
      cancelText: "Đóng",
      onOk: async () => {
        clone.reset();
        try {
          const copy = await clone.mutateAsync(contract.id);
          message.success(`Đã tạo ${copy.number}`);
          navigate(`/contracts/${copy.id}/edit`);
        } catch (error) {
          message.error(errorMessage(error));
        }
      },
    });

  const doDelete = () =>
    modal.confirm({
      title: `Xóa bản nháp ${contract.number}?`,
      content: "Không khôi phục được.",
      okText: "Xóa",
      okButtonProps: { danger: true },
      cancelText: "Đóng",
      onOk: async () => {
        try {
          await remove.mutateAsync(contract.id);
          message.success("Đã xóa hợp đồng nháp");
          navigate("/contracts");
        } catch (error) {
          message.error(errorMessage(error));
          invalidate(contract.id);
        }
      },
    });

  const primary: React.ReactNode[] = [];
  if (can("SUBMIT") && contract.status === "REVISION_REQUESTED" && can("UPDATE")) {
    primary.push(
      <Button
        key="resubmit"
        type="primary"
        onClick={() => navigate(`/contracts/${contract.id}/edit`)}
      >
        Sửa & gửi lại
      </Button>,
    );
  } else {
    if (can("SUBMIT")) {
      primary.push(
        <Button
          key="submit"
          type="primary"
          onClick={doSubmit}
          loading={submit.isPending}
          disabled={uploading}
        >
          Gửi duyệt
        </Button>,
      );
    }
    if (can("UPDATE")) {
      primary.push(
        <Button key="edit" onClick={() => navigate(`/contracts/${contract.id}/edit`)}>
          Sửa
        </Button>,
      );
    }
  }
  if (can("CREATE_ADDENDUM")) {
    primary.push(
      <Button key="addendum" onClick={() => openAddendum()}>
        Tạo phụ lục
      </Button>,
    );
  }
  const cloneIsPrimary = contract.status === "REJECTED" && can("CLONE");
  if (cloneIsPrimary) {
    primary.push(
      <Button key="clone" type="primary" onClick={doClone}>
        Nhân bản thành hợp đồng mới
      </Button>,
    );
  }
  const menu: MenuProps["items"] = [
    ...(can("PATCH_METADATA")
      ? [{ key: "title", label: "Sửa tiêu đề", onClick: () => setTitleOpen(true) }]
      : []),
    ...(can("CLONE") && !cloneIsPrimary
      ? [{ key: "clone", label: "Nhân bản thành hợp đồng mới", onClick: doClone }]
      : []),
    ...(can("DELETE")
      ? [{ key: "delete", label: "Xóa nháp", danger: true, onClick: doDelete }]
      : []),
    ...(can("CANCEL")
      ? [{ key: "cancel", label: "Hủy hợp đồng", danger: true, onClick: () => setCancelOpen(true) }]
      : []),
  ];

  const duration =
    Math.round(
      (new Date(contract.effectiveTo).getTime() - new Date(contract.effectiveFrom).getTime()) /
        86_400_000,
    ) + 1;

  return (
    <>
      <DocumentHeader
        backTo={{ path: "/contracts", label: "Hợp đồng" }}
        title={contract.number}
        tags={
          <>
            <StatusTag
              kind="CONTRACT"
              status={contract.status === "SUBMITTED" ? "UNDER_REVIEW" : contract.status}
            />
            <SigningTag state={contract.signingState} />
          </>
        }
        subtitle={
          <>
            {contract.title} ·{" "}
            <Link to={`/customers/${contract.customerId}`}>
              {contract.customerName ?? "Khách hàng"}
            </Link>{" "}
            · lần gửi {contract.revision}
            {contract.supersedesContractId && (
              <>
                {" "}
                ·{" "}
                <Link to={`/contracts/${contract.supersedesContractId}`}>thay thế hợp đồng cũ</Link>
              </>
            )}
          </>
        }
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
            {primary}
            <PdfPreviewButton load={loadContractPdf} />
            {(auditRead || auditReadAll) && (
              <Link to={`/audit/CONTRACT/${contract.id}`}>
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
      <ContractStatusBanner
        contract={contract}
        history={historyItems}
        customerStatus={customerStatus}
        onEdit={() => navigate(`/contracts/${contract.id}/edit`)}
        onClone={doClone}
        onExtend={() => openAddendum("EXTENSION")}
      />

      <DocumentLayout
        main={
          <Card size="small">
            <Tabs
              activeKey={tab}
              onChange={(key) => setParams({ tab: key }, { replace: true })}
              items={[
                {
                  key: "document",
                  label: "Xem PDF & Ghi chú",
                  children: (
                    <InlinePdfReviewPanel
                      documentType="CONTRACT"
                      documentId={contract.id}
                      documentNumber={contract.number}
                      loadPdf={loadContractPdf}
                      versionKey={contract.signingState}
                      allowCommenting={!["EXPIRED", "CANCELLED"].includes(contract.status)}
                    />
                  ),
                },
                {
                  key: "info",
                  label: "Thông tin",
                  children: (
                    <Descriptions column={{ xs: 1, md: 2 }} size="small" bordered>
                      <Descriptions.Item label="Khách hàng" span={2}>
                        <Link to={`/customers/${contract.customerId}`}>
                          {contract.customerName ?? contract.customerId}
                        </Link>
                      </Descriptions.Item>
                      <Descriptions.Item label="Hiệu lực" span={2}>
                        {formatDateRange(contract.effectiveFrom, contract.effectiveTo)} ({duration}{" "}
                        ngày)
                      </Descriptions.Item>
                      <Descriptions.Item label="Giá trị">
                        <MoneyText
                          value={contract.value.amount}
                          currency={contract.value.currency}
                          strong
                        />
                      </Descriptions.Item>
                      <Descriptions.Item label="Thanh toán">
                        {contract.paymentTerms.paymentDays} ngày ·{" "}
                        {paymentMethodLabel(contract.paymentTerms.method)}
                        {contract.paymentTerms.note && <div>“{contract.paymentTerms.note}”</div>}
                      </Descriptions.Item>
                      <Descriptions.Item label="Ký điện tử">
                        {contract.requiresESign ? (
                          <>
                            Cần ký <SigningTag state={contract.signingState} />
                            {canReadSigning && contract.approvedAt && (
                              <div>
                                <Link to={`/esign?documentType=CONTRACT&documentId=${contract.id}`}>
                                  Theo dõi ký điện tử
                                </Link>
                              </div>
                            )}
                          </>
                        ) : (
                          "Không cần ký"
                        )}
                      </Descriptions.Item>
                      <Descriptions.Item label="Duyệt lúc">
                        <DateTimeText value={contract.approvedAt} />
                      </Descriptions.Item>
                      <Descriptions.Item label="Có hiệu lực lúc">
                        <DateTimeText value={contract.activatedAt} />
                      </Descriptions.Item>
                      <Descriptions.Item label="Cập nhật">
                        <DateTimeText value={contract.updatedAt} />
                      </Descriptions.Item>
                      <Descriptions.Item label="Điều khoản dịch vụ" span={2}>
                        <Typography.Paragraph style={{ whiteSpace: "pre-wrap", margin: 0 }}>
                          {contract.serviceTerms || "—"}
                        </Typography.Paragraph>
                      </Descriptions.Item>
                      {contract.status === "ACTIVE" && (
                        <Descriptions.Item label="Còn lại" span={2}>
                          {daysFromToday(contract.effectiveTo)} ngày (đến{" "}
                          <DateText value={contract.effectiveTo} />)
                        </Descriptions.Item>
                      )}
                    </Descriptions>
                  ),
                },
                {
                  key: "services",
                  label: `Dịch vụ (${contract.services.length})`,
                  children: (
                    <ServicesTable
                      rows={contract.services}
                      catalog={services.data ?? []}
                      groups={groups.data ?? []}
                    />
                  ),
                },
                {
                  key: "addenda",
                  label: `Phụ lục (${addenda.data?.length ?? 0})`,
                  children: (
                    <>
                      {addenda.isError && <ProblemAlert error={addenda.error} />}
                      <AddendaTab
                        addenda={addenda.data ?? []}
                        loading={addenda.isLoading}
                        currency={contract.value.currency}
                        onCreate={can("CREATE_ADDENDUM") ? () => openAddendum() : undefined}
                      />
                    </>
                  ),
                },
                {
                  key: "versions",
                  label: `Phiên bản (${contract.revision})`,
                  children: <VersionsTab contractId={contract.id} />,
                },
                {
                  key: "terms",
                  label: "Điều khoản theo ngày",
                  children: (
                    <TermsAtDate contract={contract} initialDate={params.get("at") ?? undefined} />
                  ),
                },
                {
                  key: "files",
                  label: `Tệp (${contract.attachments.length})`,
                  children: (
                    <AttachmentsPanel
                      entityType="CONTRACT"
                      entityId={contract.id}
                      documentNumber={contract.number}
                      attachments={contract.attachments}
                      canUpload={can("UPLOAD_ATTACHMENT") && !submit.isPending}
                      onBusyChange={setUploading}
                      onUploaded={() => invalidate(contract.id)}
                      onDeleted={() => invalidate(contract.id)}
                    />
                  ),
                },
                {
                  key: "history",
                  label: "Lịch sử",
                  children: history.isError ? (
                    <ProblemAlert error={history.error} />
                  ) : (
                    <HistoryTimeline entries={toTimeline(historyItems)} />
                  ),
                },
              ]}
            />
          </Card>
        }
        side={
          <Flex vertical gap={16}>
            <WorkflowProgressCard
              documentType="CONTRACT"
              documentId={contract.id}
              invalidate={[contractKeys.detail(contract.id), contractKeys.history(contract.id)]}
            />
            <Card size="small" title="Hoạt động gần đây">
              <HistoryTimeline entries={toTimeline(historyItems)} limit={5} />
            </Card>
          </Flex>
        }
      />

      <ReasonModal
        open={cancelOpen}
        title={`Hủy hợp đồng ${contract.number}`}
        danger
        okText="Hủy hợp đồng"
        minLength={["APPROVED", "ACTIVE"].includes(contract.status) ? 10 : 1}
        loading={cancel.isPending}
        description="Phụ lục đã duyệt đến hạn phải được áp dụng xong trước khi hủy. Các phụ lục tương lai hoặc chưa duyệt sẽ bị hủy cùng hợp đồng; lịch sử và bản chính được giữ nguyên."
        onCancel={() => setCancelOpen(false)}
        onSubmit={async (reason) => {
          cancel.reset();
          try {
            await cancel.mutateAsync({ id: contract.id, reason });
            message.success("Đã hủy hợp đồng");
            setCancelOpen(false);
          } catch (error) {
            message.error(errorMessage(error));
          }
        }}
      />
      <Modal
        open={titleOpen}
        title="Sửa tiêu đề"
        okText="Lưu"
        cancelText="Đóng"
        confirmLoading={patchTitle.isPending}
        destroyOnHidden
        onCancel={() => setTitleOpen(false)}
        onOk={async () => {
          try {
            await patchTitle.mutateAsync({ id: contract.id, title: newTitle.trim() });
            message.success("Đã cập nhật tiêu đề");
            setTitleOpen(false);
          } catch (error) {
            message.error(errorMessage(error));
          }
        }}
      >
        <Typography.Paragraph type="secondary">
          Hợp đồng đã duyệt chỉ đổi được tiêu đề; giá trị, thời hạn, thanh toán, dịch vụ phải đổi
          bằng phụ lục (CTR-07).
        </Typography.Paragraph>
        <Input
          aria-label="Tiêu đề mới"
          value={newTitle}
          maxLength={255}
          onChange={(event) => setNewTitle(event.target.value)}
        />
      </Modal>
      {drawerOpen && (
        <AddendumDrawer
          contract={contract}
          open={drawerOpen}
          initialType={addendumType}
          onClose={() => setDrawerOpen(false)}
        />
      )}
      <OtpSigningModal
        open={signOtpOpen}
        documentType="CONTRACT"
        documentId={contract.id}
        documentNumber={contract.number}
        title="Ban Giám đốc xác thực OTP để ký điện tử Hợp đồng"
        description="Xác thực bằng mã OTP 6 số gửi về số điện thoại của Ban Giám đốc để ký điện tử và đóng dấu mộc lên Hợp đồng."
        confirmLabel="Xác nhận OTP & Ký hợp đồng"
        onCancel={() => setSignOtpOpen(false)}
        onVerified={async (challengeId) => {
          await sendESign.mutateAsync(challengeId);
        }}
      />
    </>
  );
}
