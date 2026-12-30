import { useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { App, Button, Card, Col, Flex, Grid, Result, Row, Skeleton, Space, Tag, Typography } from "antd";
import { ExportOutlined } from "@ant-design/icons";
import { Link, useNavigate, useParams } from "react-router-dom";

import { SigningStatusSideCard } from "@/features/esign";
import { nextInQueue, removeFromQueue } from "@/features/inbox/lib/nextItem";
import {
  ApprovalActionModal,
  fromInstanceHistory,
  HistoryTimeline,
  useActingOnBehalfOf,
  useWorkflowInstancesOfDocument,
  WorkflowProgressCard,
  type ApprovalActionType,
} from "@/features/workflow";
import { DocumentHeader } from "@/shared/components/document/DocumentHeader";
import { DocumentLink } from "@/shared/components/document/DocumentLink";
import { ProblemAlert } from "@/shared/components/feedback/ProblemAlert";
import { StatusTag } from "@/shared/components/status/StatusTag";
import { formatMoney } from "@/shared/lib/format";
import { http } from "@/shared/lib/http";
import { statusOf } from "@/shared/lib/problem";
import { documentTypeLabel } from "@/shared/lib/statusLabels";

import { DocumentSummaryCard } from "../components/DocumentSummaryCard";
import { MobileActionBar } from "../components/MobileActionBar";
import { MyTaskCard } from "../components/MyTaskCard";
import { PreviousSubmissions } from "../components/PreviousSubmissions";
import { ReviewDocumentPreview } from "../components/ReviewDocumentPreview";
import { StatusCard } from "../components/StatusCard";
import { documentQueryKeys } from "../lib/documentKeys";
import { readOpenNext, writeOpenNext } from "../lib/preferences";

export function ReviewPage() {
  const { documentType = "", documentId = "" } = useParams();
  const navigate = useNavigate();
  const { message } = App.useApp();
  const screens = Grid.useBreakpoint();
  const isMobile = screens.md === false;
  const query = useWorkflowInstancesOfDocument(documentType, documentId);
  const instance = query.data?.[0];
  const onBehalfOf = useActingOnBehalfOf(instance);
  const [action, setAction] = useState<ApprovalActionType | null>(null);
  const [openNext, setOpenNext] = useState(readOpenNext);
  const signingQuery = useQuery({
    queryKey: ["review-signing", documentType, documentId],
    queryFn: () =>
      http
        .get<{ items: { status: string }[] }>("/v1/signing-sessions", {
          params: { documentType, documentId, page: 0, size: 5 },
        })
        .then((r) => r.data),
    enabled: ["CONTRACT", "ADDENDUM", "PAYMENT_SHEET"].includes(documentType) && !!documentId,
    retry: false,
  });
  const isSigned = signingQuery.data?.items?.[0]?.status === "SIGNED";

  if (query.isLoading) {
    return (
      <Row gutter={[16, 16]}>
        <Col xs={24} xl={16}>
          <Card>
            <Skeleton active paragraph={{ rows: 8 }} />
          </Card>
        </Col>
        <Col xs={24} xl={8}>
          <Card>
            <Skeleton active paragraph={{ rows: 6 }} />
          </Card>
        </Col>
      </Row>
    );
  }

  if (query.isError) {
    const status = statusOf(query.error);
    if (status === 403) {
      return (
        <Result
          status="403"
          title="Bạn không có quyền xem hồ sơ này"
          subTitle="Chỉ những người tham gia quy trình duyệt hoặc có quyền theo phạm vi mới mở được hồ sơ này."
          extra={
            <Link to="/">
              <Button type="primary">Về Inbox</Button>
            </Link>
          }
        />
      );
    }
    if (status === 404) return <NotFound />;
    return <ProblemAlert error={query.error} />;
  }

  if (!instance) return <NotFound />;

  const previous = query.data!.slice(1);
  const canAct = instance.canAct && instance.status === "RUNNING";
  const doc = instance.document;
  const hasSigningSide = ["CONTRACT", "ADDENDUM", "PAYMENT_SHEET"].includes(instance.documentType);

  const handleDone = () => {
    const current = { documentType, documentId };
    removeFromQueue(current);
    if (!openNext) return;
    const next = nextInQueue(current);
    if (next) {
      navigate(`/review/${next.documentType}/${next.documentId}`);
    } else {
      message.success("Bạn đã xử lý xong toàn bộ hồ sơ trong Inbox.");
      navigate("/");
    }
  };

  return (
    <>
      <DocumentHeader
        backTo={{ path: "/", label: "Inbox" }}
        title={`${documentTypeLabel(instance.documentType)} ${doc.number ?? ""}`.trim()}
        tags={
          <Space size={4}>
            <StatusTag kind="WORKFLOW" status={instance.status} />
            {isSigned && (
              <Tag color="green" style={{ marginInlineEnd: 0 }}>
                Đã ký
              </Tag>
            )}
            {instance.round > 1 && (
              <Typography.Text type="secondary">vòng {instance.round}</Typography.Text>
            )}
          </Space>
        }
        subtitle={[
          doc.title,
          doc.customerName,
          doc.amount !== null ? formatMoney(doc.amount, doc.currency) : null,
        ]
          .filter(Boolean)
          .join(" · ")}
        actions={
          <DocumentLink type={instance.documentType} id={instance.documentId}>
            <Button icon={<ExportOutlined />}>Mở hồ sơ gốc</Button>
          </DocumentLink>
        }
      />

      {canAct ? (
        <div className="pf-review-sticky-bar">
          <MyTaskCard
            instance={instance}
            onBehalfOf={onBehalfOf}
            openNext={openNext}
            onOpenNextChange={(value) => {
              setOpenNext(value);
              writeOpenNext(value);
            }}
            onAction={setAction}
            hideButtons={isMobile}
          />
        </div>
      ) : (
        <div style={{ marginBottom: 16 }}>
          <StatusCard instance={instance} />
        </div>
      )}

      {/* Hàng 1: Tóm tắt hồ sơ | Tiến độ duyệt — thẳng đầu & chân nhau 100% */}
      <Row gutter={[16, 16]} align="stretch">
        <Col xs={24} xl={16} style={{ display: "flex" }}>
          <DocumentSummaryCard instance={instance} style={{ width: "100%", height: "100%" }} />
        </Col>
        <Col xs={24} xl={8} style={{ display: "flex" }}>
          <WorkflowProgressCard
            documentType={instance.documentType}
            documentId={instance.documentId}
            instance={instance}
            showActions={false}
            showReviewLink={false}
            style={{ width: "100%", height: "100%" }}
          />
        </Col>
      </Row>

      {/* Hàng 2: Tài liệu trực tiếp + Ghi chú theo điều khoản | Chi tiết phiên ký — 3 khung thẳng hàng nhau */}
      <Row gutter={[16, 16]} align="stretch" style={{ marginTop: 16 }}>
        <Col xs={24} xl={hasSigningSide ? 16 : 24} style={{ display: "flex" }}>
          <div style={{ width: "100%", height: "100%" }}>
            <ReviewDocumentPreview
              documentType={instance.documentType}
              documentId={instance.documentId}
              documentNumber={doc.number}
            />
          </div>
        </Col>
        {hasSigningSide && (
          <Col xs={24} xl={8} style={{ display: "flex" }}>
            <SigningStatusSideCard
              documentType={instance.documentType}
              documentId={instance.documentId}
              workflowStatus={instance.status}
              alwaysShow
              style={{ width: "100%", height: "100%" }}
            />
          </Col>
        )}
      </Row>

      {/* Hàng 3: Lịch sử duyệt tràn ngang 100% */}
      <Flex vertical gap={16} style={{ marginTop: 16 }}>
        <Card size="small" title={`Lịch sử duyệt (${instance.history.length})`}>
          <HistoryTimeline entries={fromInstanceHistory(instance.history)} />
        </Card>
        <PreviousSubmissions instances={previous} />
      </Flex>

      {canAct && isMobile && <MobileActionBar instance={instance} onAction={setAction} />}

      {canAct && (
        <ApprovalActionModal
          instance={instance}
          action={action}
          onClose={() => setAction(null)}
          invalidate={documentQueryKeys(documentType, documentId)}
          onDone={handleDone}
        />
      )}
    </>
  );
}

function NotFound() {
  return (
    <Result
      status="404"
      title="Không tìm thấy hồ sơ"
      subTitle="Hồ sơ không tồn tại hoặc chưa được gửi phê duyệt."
      extra={
        <Link to="/">
          <Button type="primary">Về Inbox</Button>
        </Link>
      }
    />
  );
}
