import { useEffect, useMemo, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import {
  Alert,
  App,
  Button,
  Card,
  Col,
  Empty,
  Input,
  List,
  Row,
  Space,
  Spin,
  Tag,
  Typography,
} from "antd";
import {
  CheckCircleOutlined,
  DownloadOutlined,
  ExportOutlined,
  MessageOutlined,
  ReloadOutlined,
  SafetyCertificateOutlined,
  SendOutlined,
} from "@ant-design/icons";

import { RelativeTime } from "@/shared/components/data/DateText";
import { errorMessage } from "@/shared/lib/problem";
import type { ContractPdf } from "../api/pdf";
import {
  addReviewNote,
  fetchReviewNotes,
  toggleResolveReviewNote,
} from "../api/reviewNotes";

interface Props {
  documentType: "CONTRACT" | "ADDENDUM";
  documentId: string;
  documentNumber: string;
  loadPdf: () => Promise<ContractPdf>;
  allowCommenting?: boolean;
  requiresESign?: boolean;
  versionKey?: string | null;
  height?: number;
}

export function InlinePdfReviewPanel({
  documentType,
  documentId,
  documentNumber,
  loadPdf,
  allowCommenting = true,
  requiresESign = true,
  versionKey,
  height = 680,
}: Props) {
  const { message } = App.useApp();
  const queryClient = useQueryClient();
  const [sectionRef, setSectionRef] = useState("");
  const [content, setContent] = useState("");

  const pdfQuery = useQuery({
    queryKey: ["inline-pdf", documentType, documentId, versionKey ?? ""],
    queryFn: () => loadPdf(),
    staleTime: 0,
    gcTime: 0,
    retry: false,
  });

  const pdfMeta = pdfQuery.data ?? null;
  const pdfLoading = pdfQuery.isPending || pdfQuery.isFetching;
  const pdfError = pdfQuery.error ? errorMessage(pdfQuery.error) : null;
  const pdfUrl = useMemo(
    () => (pdfMeta ? URL.createObjectURL(pdfMeta.content) : null),
    [pdfMeta],
  );

  useEffect(() => {
    return () => {
      if (pdfUrl) URL.revokeObjectURL(pdfUrl);
    };
  }, [pdfUrl]);

  const notesKey = ["review-notes", documentType, documentId];
  const notesQuery = useQuery({
    queryKey: notesKey,
    queryFn: () => fetchReviewNotes(documentType, documentId),
  });

  const addMutation = useMutation({
    mutationFn: () =>
      addReviewNote(documentType, documentId, {
        sectionRef: sectionRef.trim() || undefined,
        content: content.trim(),
      }),
    onSuccess: () => {
      setSectionRef("");
      setContent("");
      message.success("Đã thêm ghi chú chỉnh sửa");
      void queryClient.invalidateQueries({ queryKey: notesKey });
    },
    onError: (err) => message.error(errorMessage(err)),
  });

  const resolveMutation = useMutation({
    mutationFn: ({ noteId, resolved }: { noteId: string; resolved: boolean }) =>
      toggleResolveReviewNote(documentType, documentId, noteId, resolved),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: notesKey });
    },
    onError: (err) => message.error(errorMessage(err)),
  });

  const downloadPdf = () => {
    if (!pdfUrl) return;
    const link = document.createElement("a");
    link.href = pdfUrl;
    link.download = `${documentNumber.replace(/\//g, "-")}.pdf`;
    document.body.appendChild(link);
    link.click();
    link.remove();
  };

  const openNotesCount = (notesQuery.data ?? []).filter((n) => !n.resolved).length;

  return (
    <Row gutter={[16, 16]} align="stretch" style={{ height: "100%" }}>
      <Col xs={24} xl={15} style={{ display: "flex" }}>
        <Card
          size="small"
          style={{ width: "100%", height: "100%", display: "flex", flexDirection: "column" }}
          styles={{ body: { flex: 1, display: "flex", flexDirection: "column" } }}
          title={
            <Space size={6}>
              <span>Tài liệu trực tiếp</span>
              {pdfMeta &&
                (pdfMeta.signed ? (
                  <Tag color="green" icon={<SafetyCertificateOutlined />} style={{ marginInlineEnd: 0 }}>
                    Đã ký (Có dấu mộc)
                  </Tag>
                ) : pdfMeta.draft ? (
                  <Tag color="gold" style={{ marginInlineEnd: 0 }}>
                    Bản dự thảo
                  </Tag>
                ) : requiresESign ? (
                  <Tag color="blue" icon={<SafetyCertificateOutlined />} style={{ marginInlineEnd: 0 }}>
                    Chính thức (Chưa ký)
                  </Tag>
                ) : (
                  <Tag color="green" icon={<SafetyCertificateOutlined />} style={{ marginInlineEnd: 0 }}>
                    Chính thức (Đã duyệt)
                  </Tag>
                ))}
            </Space>
          }
          extra={
            <Space size="small">
              <Button
                size="small"
                icon={<ReloadOutlined />}
                onClick={() => void pdfQuery.refetch()}
                loading={pdfLoading}
              >
                Tải lại
              </Button>
              <Button
                size="small"
                icon={<DownloadOutlined />}
                disabled={!pdfUrl}
                onClick={downloadPdf}
              >
                Tải về
              </Button>
              <Button
                size="small"
                icon={<ExportOutlined />}
                disabled={!pdfUrl}
                onClick={() => pdfUrl && window.open(pdfUrl, "_blank", "noopener")}
              >
                Mở tab mới
              </Button>
            </Space>
          }
        >
          {pdfLoading ? (
            <div style={{ textAlign: "center", padding: "80px 0" }}>
              <Spin tip="Đang tải tài liệu PDF..." />
            </div>
          ) : pdfError ? (
            <Alert type="error" showIcon title="Không thể hiển thị PDF trực tiếp" description={pdfError} />
          ) : pdfUrl ? (
            <iframe
              title={`Xem PDF ${documentNumber}`}
              src={pdfUrl}
              style={{
                width: "100%",
                height,
                border: "1px solid #d9d9d9",
                borderRadius: 6,
                background: "#f5f5f5",
              }}
            />
          ) : null}
        </Card>
      </Col>
      <Col xs={24} xl={9} style={{ display: "flex" }}>
        <Card
          size="small"
          style={{ width: "100%", height: "100%", display: "flex", flexDirection: "column" }}
          styles={{ body: { flex: 1, display: "flex", flexDirection: "column" } }}
          title={
            <Space>
              <MessageOutlined />
              <span>Ghi chú theo điều khoản</span>
              {openNotesCount > 0 && <Tag color="orange">{openNotesCount} chưa xử lý</Tag>}
            </Space>
          }
        >
          <Typography.Paragraph type="secondary" style={{ fontSize: 12, marginBottom: 12 }}>
            Góp ý chi tiết từng mục trên PDF; bấm &lsquo;Yêu cầu sửa&rsquo; ở thanh phía trên để trả
            hồ sơ về cho người lập.
          </Typography.Paragraph>
          {allowCommenting && (
            <Space direction="vertical" style={{ width: "100%", marginBottom: 16 }} size={8}>
              <Input
                placeholder="Vị trí / Điều khoản (vd: Điều 4 - Thanh toán)"
                value={sectionRef}
                maxLength={120}
                onChange={(e) => setSectionRef(e.target.value)}
              />
              <Input.TextArea
                rows={3}
                placeholder="Nhập góp ý chỉnh sửa trực tiếp khi xem tài liệu..."
                value={content}
                onChange={(e) => setContent(e.target.value)}
              />
              <Button
                type="primary"
                icon={<SendOutlined />}
                block
                loading={addMutation.isPending}
                disabled={content.trim().length < 3}
                onClick={() => addMutation.mutate()}
              >
                Lưu ghi chú
              </Button>
            </Space>
          )}
          <div style={{ flex: 1, overflowY: "auto", maxHeight: Math.max(260, height - 120) }}>
            {notesQuery.isLoading ? (
              <Spin />
            ) : (notesQuery.data ?? []).length === 0 ? (
              <Empty
                image={Empty.PRESENTED_IMAGE_SIMPLE}
                description="Chưa có ghi chú theo điều khoản nào cho tài liệu này."
              />
            ) : (
              <List
                size="small"
                dataSource={notesQuery.data}
                renderItem={(note) => (
                  <List.Item
                    style={{
                      opacity: note.resolved ? 0.65 : 1,
                      background: note.resolved ? "#fafafa" : "#fffbe6",
                      borderRadius: 6,
                      padding: "8px 10px",
                      marginBottom: 8,
                      border: note.resolved ? "1px solid #f0f0f0" : "1px solid #ffe58f",
                    }}
                  >
                    <div style={{ width: "100%" }}>
                      <div
                        style={{
                          display: "flex",
                          justifyContent: "space-between",
                          alignItems: "center",
                          gap: 8,
                          marginBottom: 4,
                        }}
                      >
                        <Typography.Text strong style={{ fontSize: 13 }}>
                          {note.authorName}
                        </Typography.Text>
                        <Button
                          size="small"
                          type={note.resolved ? "default" : "link"}
                          icon={<CheckCircleOutlined />}
                          loading={resolveMutation.isPending}
                          onClick={() =>
                            resolveMutation.mutate({ noteId: note.id, resolved: !note.resolved })
                          }
                        >
                          {note.resolved ? "Mở lại" : "Đã sửa"}
                        </Button>
                      </div>
                      {note.sectionRef && (
                        <div style={{ marginBottom: 4 }}>
                          <Tag color="blue">{note.sectionRef}</Tag>
                        </div>
                      )}
                      <Typography.Paragraph
                        style={{
                          marginBottom: 4,
                          whiteSpace: "pre-wrap",
                          textDecoration: note.resolved ? "line-through" : "none",
                        }}
                      >
                        {note.content}
                      </Typography.Paragraph>
                      <Typography.Text type="secondary" style={{ fontSize: 11 }}>
                        <RelativeTime value={note.createdAt} />
                        {note.resolved ? " · Đã xử lý" : ""}
                      </Typography.Text>
                    </div>
                  </List.Item>
                )}
              />
            )}
          </div>
        </Card>
      </Col>
    </Row>
  );
}
