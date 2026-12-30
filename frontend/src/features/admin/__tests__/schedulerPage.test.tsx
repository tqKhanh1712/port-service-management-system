import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { meFixture } from "@/test/fixtures";
import { renderWithProviders } from "@/test/render";

import { fetchScheduledJobs, runScheduledJob, type ScheduledJobInfo } from "../api/scheduler";
import { SchedulerPage } from "../pages/SchedulerPage";

const jobs: ScheduledJobInfo[] = [
  {
    name: "f11-contract-expiry-reminder",
    jobType: "ContractReminderJob",
    scheduleKind: "cron",
    cron: "0 0 8 * * *",
    timeZone: "Asia/Ho_Chi_Minh",
    fixedDelay: null,
    automaticEnabled: true,
    error: null,
  },
  {
    name: "broken-job",
    jobType: "BrokenJob",
    scheduleKind: "unavailable",
    cron: null,
    timeZone: null,
    fixedDelay: null,
    automaticEnabled: false,
    error: "Invalid cron expression",
  },
];

vi.mock("@/features/admin/api/scheduler", async (importOriginal) => ({
  ...(await importOriginal<object>()),
  fetchScheduledJobs: vi.fn(() => Promise.resolve(jobs)),
  runScheduledJob: vi.fn(() =>
    Promise.resolve({
      name: "f11-contract-expiry-reminder",
      status: "SUCCEEDED",
      durationMs: 42,
      error: null,
    }),
  ),
}));

const admin = meFixture({
  roles: ["ADMIN"],
  dataScope: "ALL",
  permissions: ["System.Admin"],
});

describe("SchedulerPage", () => {
  it("lists scheduled jobs and runs a job with an idempotency key", async () => {
    renderWithProviders(<SchedulerPage />, { me: admin });

    expect(await screen.findByText("f11-contract-expiry-reminder")).toBeInTheDocument();
    expect(screen.getByText("Cron 0 0 8 * * *")).toBeInTheDocument();
    expect(screen.getByText("Asia/Ho_Chi_Minh")).toBeInTheDocument();
    expect(screen.getByText("Cấu hình lỗi")).toBeInTheDocument();

    const runButtons = screen.getAllByRole("button", { name: /Chạy thử/ });
    expect(runButtons[1]).toBeDisabled();
    await userEvent.click(runButtons[0]!);

    await waitFor(() =>
      expect(runScheduledJob).toHaveBeenCalledWith(
        "f11-contract-expiry-reminder",
        expect.any(String),
      ),
    );
    expect(await screen.findByText(/Đã chạy f11-contract-expiry-reminder/)).toBeInTheDocument();
    expect(fetchScheduledJobs).toHaveBeenCalled();
  });
});
