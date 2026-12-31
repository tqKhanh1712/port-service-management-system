import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { AxiosError, type AxiosResponse } from "axios";

import { meFixture } from "@/test/fixtures";
import { renderWithProviders } from "@/test/render";

import type { PeriodResponse, VolumeRecord } from "./api/volume";
import { VolumePeriodPage } from "./pages/VolumePeriodPage";

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() }));
vi.mock("@/shared/lib/http", () => ({ http: api }));

const LEAD = ["Volume.Read", "Volume.Record", "Volume.Lock", "Volume.ReopenPeriod"];

const record = (overrides: Partial<VolumeRecord>): VolumeRecord => ({
  id: "request-1",
  serviceCode: "CONT20_HANDLING",
  occurredOn: "2026-10-05",
  quantity: 10,
  uom: "CONT20",
  source: "MANUAL",
  status: "PENDING_RECONCILE",
  recordKind: "REQUEST",
  ...overrides,
});
const requested = record({});
const handled = record({
  id: "actual-1",
  quantity: 8,
  recordKind: "ACTUAL",
  parentRecordId: "request-1",
});
const confirmed = [requested, handled].map((x) => ({ ...x, status: "CONFIRMED" as const }));

function setup(period: Partial<PeriodResponse>, permissions = LEAD) {
  const data: PeriodResponse = {
    id: "period-1",
    contractId: "contract-1",
    customerId: "customer-1",
    periodFrom: "2026-10-01",
    periodTo: "2026-10-31",
    status: "OPEN",
    lockSeq: 0,
    records: [requested, handled],
    ...period,
  };
  api.get.mockImplementation((url: string) =>
    url === "/v1/volume-periods/period-1"
      ? Promise.resolve({ data })
      : url.endsWith("/summary")
        ? Promise.resolve({
            data: { periodId: data.id, status: data.status, lockSeq: 0, services: [] },
          })
        : Promise.reject(new Error(`not needed: ${url}`)),
  );
  renderWithProviders(<VolumePeriodPage />, {
    me: meFixture({ permissions }),
    route: "/volume?periodId=period-1",
    path: "/volume",
  });
}

const lockButton = () => screen.findByRole("button", { name: /Khóa & Ký xác nhận/ });

beforeEach(() => vi.clearAllMocks());

it("flags the difference between requested and handled quantity and blocks locking until it is reconciled", async () => {
  const user = userEvent.setup();
  setup({});
  api.post.mockResolvedValue({ data: { confirmed: 2 } });

  expect(await screen.findByText(/Lệch -2 CONT20/)).toBeInTheDocument();
  expect(await lockButton()).toBeDisabled();

  await user.click(screen.getByRole("button", { name: /Xác nhận đối soát \(2\)/ }));
  const dialog = await screen.findByRole("dialog");
  await user.click(within(dialog).getAllByRole("button").at(-1)!);

  await waitFor(() =>
    expect(api.post).toHaveBeenCalledWith(
      "/v1/volume-periods/period-1/records:confirm",
      expect.objectContaining({ recordIds: ["request-1", "actual-1"], all: false }),
      expect.anything(),
    ),
  );
});

it("allows locking once every record is reconciled", async () => {
  setup({ records: confirmed });
  expect(await lockButton()).toBeEnabled();
});

it("does not offer locking to operations staff", async () => {
  setup({ records: confirmed }, ["Volume.Read", "Volume.Record"]);
  expect(await screen.findByText(/Lệch -2 CONT20/)).toBeInTheDocument();
  expect(screen.queryByRole("button", { name: /Khóa & Ký xác nhận/ })).not.toBeInTheDocument();
});

it("shows a reader the figures without any editing action", async () => {
  setup({}, ["Volume.Read"]);
  expect(await screen.findByText("Bạn đang ở chế độ chỉ đọc")).toBeInTheDocument();
  expect(screen.getByText(/Lệch -2 CONT20/)).toBeInTheDocument();
  expect(
    screen.queryByRole("button", { name: /Sửa|Xóa|Khóa|Xác nhận đối soát/ }),
  ).not.toBeInTheDocument();
});

it("explains why a period used by a payment sheet cannot be reopened", async () => {
  const user = userEvent.setup();
  setup({ status: "LOCKED", lockSeq: 1, signedAt: "2026-11-01T02:00:00Z", records: confirmed });
  api.post.mockRejectedValue(
    new AxiosError("conflict", undefined, undefined, undefined, {
      status: 409,
      data: { status: 409, errorCode: "VOL_PERIOD_HELD_BY_BILLING" },
    } as AxiosResponse),
  );

  await user.click(await screen.findByRole("button", { name: "Mở lại kỳ" }));
  const dialog = await screen.findByRole("dialog");
  await user.type(within(dialog).getByRole("textbox"), "ngắn");
  await user.click(within(dialog).getByRole("button", { name: "Mở lại" }));
  expect(await screen.findByText("Lý do phải có ít nhất 10 ký tự.")).toBeInTheDocument();
  expect(api.post).not.toHaveBeenCalled();

  await user.type(within(dialog).getByRole("textbox"), " nhưng đã bổ sung");
  await user.click(within(dialog).getByRole("button", { name: "Mở lại" }));
  expect(
    await screen.findByText(/sử dụng lập bảng thanh toán\. Không thể mở lại/),
  ).toBeInTheDocument();
});
