import { idempotencyHeader } from "@/shared/hooks/useIdempotentMutation";
import { http } from "@/shared/lib/http";

export interface ScheduledJobInfo {
  name: string;
  jobType: string;
  scheduleKind: "cron" | "fixed-delay" | "unavailable" | string;
  cron: string | null;
  timeZone: string | null;
  fixedDelay: string | null;
  automaticEnabled: boolean;
  error: string | null;
}

export interface ScheduledJobRunResult {
  name: string;
  status: "SUCCEEDED" | "FAILED" | "LOCKED" | string;
  durationMs: number;
  error: string | null;
}

export function fetchScheduledJobs(): Promise<ScheduledJobInfo[]> {
  return http.get<ScheduledJobInfo[]>("/v1/admin/scheduler/jobs").then((res) => res.data);
}

export function runScheduledJob(name: string, key: string): Promise<ScheduledJobRunResult> {
  return http
    .post<ScheduledJobRunResult>(
      `/v1/admin/scheduler/jobs/${encodeURIComponent(name)}/run`,
      null,
      {
        ...idempotencyHeader(key),
        timeout: 300_000,
      },
    )
    .then((res) => res.data);
}
