import { Alert, App, Button, Card, Space, Table, Tag, Tooltip, Typography } from "antd";
import { PlayCircleOutlined, ReloadOutlined, WarningOutlined } from "@ant-design/icons";

import { ProblemAlert } from "@/shared/components/feedback/ProblemAlert";
import { PageHeader } from "@/shared/components/page/PageHeader";
import { errorMessage } from "@/shared/lib/problem";

import type { ScheduledJobInfo, ScheduledJobRunResult } from "../api/scheduler";
import { useRunScheduledJob, useScheduledJobs } from "../hooks/useIdentityAdmin";

function scheduleText(job: ScheduledJobInfo) {
  if (job.error) return "Không xác định";
  if (job.scheduleKind === "cron") return `Cron ${job.cron ?? "—"}`;
  if (job.scheduleKind === "fixed-delay") return `Mỗi ${job.fixedDelay ?? "—"}`;
  return job.scheduleKind;
}

function resultMessage(result: ScheduledJobRunResult) {
  if (result.status === "SUCCEEDED") return `Đã chạy ${result.name} (${result.durationMs} ms)`;
  if (result.status === "LOCKED") return `${result.name} đang được tiến trình khác chạy`;
  return `Chạy ${result.name} thất bại`;
}

export function SchedulerPage() {
  const { message, notification } = App.useApp();
  const jobs = useScheduledJobs();
  const run = useRunScheduledJob();
  const rows = jobs.data ?? [];

  const runJob = (job: ScheduledJobInfo) => {
    run.resetKey();
    run.mutate(job.name, {
      onSuccess: (result) => {
        if (result.status === "SUCCEEDED") {
          message.success(resultMessage(result));
        } else if (result.status === "LOCKED") {
          message.warning(resultMessage(result));
        } else {
          notification.error({
            title: resultMessage(result),
            description: result.error ?? "Job trả về lỗi không xác định.",
          });
        }
      },
      onError: (error) =>
        notification.error({ title: "Chạy job thất bại", description: errorMessage(error) }),
    });
  };

  return (
    <>
      <PageHeader
        title="Job định kỳ"
        subtitle="Danh sách các công việc chạy theo lịch đã đăng ký trong hệ thống. Có thể chạy thử thủ công; job vẫn dùng khóa chống chạy trùng và cơ chế chống lặp nghiệp vụ của từng job."
        extra={
          <Button
            icon={<ReloadOutlined />}
            loading={jobs.isFetching && !jobs.isLoading}
            onClick={() => void jobs.refetch()}
          >
            Làm mới
          </Button>
        }
      />
      {jobs.isSuccess && rows.length === 0 && (
        <Alert
          type="info"
          showIcon
          style={{ marginBottom: 16 }}
          title="Chưa có job định kỳ nào"
          description="Không tìm thấy job nào được đăng ký trong tiến trình này."
        />
      )}
      <Card size="small">
        {jobs.isError ? (
          <ProblemAlert error={jobs.error} />
        ) : (
          <Table<ScheduledJobInfo>
            rowKey="name"
            size="middle"
            loading={jobs.isLoading}
            dataSource={rows}
            pagination={rows.length > 20 ? { pageSize: 20 } : false}
            scroll={{ x: 900 }}
            locale={{ emptyText: "Chưa có job định kỳ" }}
            columns={[
              {
                title: "Job",
                dataIndex: "name",
                render: (name: string, job) => (
                  <Space direction="vertical" size={0}>
                    <Typography.Text strong>{name}</Typography.Text>
                    <Typography.Text type="secondary">{job.jobType}</Typography.Text>
                  </Space>
                ),
              },
              {
                title: "Lịch chạy",
                key: "schedule",
                render: (_, job) => (
                  <Space direction="vertical" size={0}>
                    <Typography.Text>{scheduleText(job)}</Typography.Text>
                    {job.timeZone && (
                      <Typography.Text type="secondary">{job.timeZone}</Typography.Text>
                    )}
                    {job.error && (
                      <Tooltip title={job.error}>
                        <Tag icon={<WarningOutlined />} color="error">
                          Cấu hình lỗi
                        </Tag>
                      </Tooltip>
                    )}
                  </Space>
                ),
              },
              {
                title: "Tự động",
                dataIndex: "automaticEnabled",
                render: (enabled: boolean) => (
                  <Tag color={enabled ? "green" : "default"}>
                    {enabled ? "Đang bật" : "Đang tắt"}
                  </Tag>
                ),
              },
              {
                title: "Thao tác",
                key: "actions",
                render: (_, job) => (
                  <Button
                    icon={<PlayCircleOutlined />}
                    loading={run.isPending && run.variables === job.name}
                    disabled={!!job.error}
                    onClick={() => runJob(job)}
                  >
                    Chạy thử
                  </Button>
                ),
              },
            ]}
          />
        )}
      </Card>
    </>
  );
}
