import { Route, Routes } from "react-router-dom";
import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { renderWithProviders } from "@/test/render";
import { meFixture } from "@/test/fixtures";

import { PaymentSheetDetailPage } from "./pages/PaymentSheetDetailPage";

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), patch: vi.fn() }));
vi.mock("@/shared/lib/http", () => ({ http: api }));

const baseDetail = {
  contractNumber: "HD-2026-SAOMAI",
  customerName: "Công ty CP Logistics Sao Mai",
  pendingCorrection: null as {
    reason: string;
    requestedBy: string | null;
    requestedAt: string;
  } | null,
  sheet: {
    id: "0192f0a1-0000-7000-8000-000000000099",
    number: "PS-202608-00001",
    kind: "ORIGINAL",
    contractId: "0192f0b1-0000-7000-8000-000000000301",
    customerId: "0192f0b0-0000-7000-8000-000000000002",
    periodId: "0192f0c2-0000-7000-8000-000000000311",
    periodFrom: "2026-08-01",
    periodTo: "2026-08-31",
    volumeLockSeq: 1,
    currency: "VND",
    status: "CALCULATED",
    subtotal: 15200000,
    taxTotal: 1216000,
    grandTotal: 16416000,
    version: 2,
    adjustmentEffect: null,
    adjustsSheetId: null,
    workflowInstanceId: null,
    signingSessionId: null,
    signedFileId: null,
  },
  lines: [
    {
      id: "line-1",
      lineNo: 1,
      serviceCode: "CONT40_HANDLING",
      serviceNameSnapshot: "Xếp dỡ cont 40'",
      uomSnapshot: "CONT40",
      segmentFrom: "2026-08-01",
      segmentTo: "2026-08-15",
      actualQuantity: 4,
      billedQuantity: 4,
      unitPriceSnapshot: 950000,
      amount: 3800000,
      taxRateSnapshot: 0.08,
      taxAmount: 304000,
      manualDelta: 0,
      manualReason: null,
      adjustsLineId: null,
    },
  ],
};

function renderPage(
  detail = baseDetail,
  permissions = [
    "PaymentSheet.Read",
    "PaymentSheet.Create",
    "PaymentSheet.Reconcile",
    "Contract.Read",
    "Customer.Read",
    "Audit.Read",
  ],
) {
  api.get.mockResolvedValue({ data: detail });
  api.post.mockResolvedValue({ data: detail });
  return renderWithProviders(
    <Routes>
      <Route path="/billing/:id" element={<PaymentSheetDetailPage />} />
    </Routes>,
    {
      route: `/billing/${detail.sheet.id}`,
      me: meFixture({ permissions }),
    },
  );
}

beforeEach(() => vi.clearAllMocks());

it("hiện banner cảnh báo lý do sai lệch khi đang chờ sửa nguồn và hiện thuế suất snapshot", async () => {
  renderPage({
    ...baseDetail,
    pendingCorrection: {
      reason: "Thiếu 5 container 40 feet ngày 25/08 theo biên bản hiện trường.",
      requestedBy: "Phạm Thị Dung",
      requestedAt: "2026-12-04T09:15:00Z",
    },
  });

  expect(
    await screen.findByText(/Đang có yêu cầu ghi nhận sai lệch/i),
  ).toBeInTheDocument();
  expect(
    screen.getByText(/Thiếu 5 container 40 feet ngày 25\/08 theo biên bản hiện trường\./i),
  ).toBeInTheDocument();
  expect(screen.getByText(/Phạm Thị Dung/i)).toBeInTheDocument();
  expect(screen.getByText("304.000 (8%)")).toBeInTheDocument();
  expect(screen.getByRole("link", { name: /Lịch sử thay đổi/ })).toHaveAttribute(
    "href",
    `/audit/PAYMENT_SHEET/${baseDetail.sheet.id}`,
  );
  expect(screen.getByRole("link", { name: "HD-2026-SAOMAI" })).toHaveAttribute(
    "href",
    `/contracts/${baseDetail.sheet.contractId}`,
  );
  expect(screen.getByRole("link", { name: "Công ty CP Logistics Sao Mai" })).toHaveAttribute(
    "href",
    `/customers/${baseDetail.sheet.customerId}`,
  );
});

it("chỉ hiển thị chữ thường thay vì link khi tài khoản không có quyền đọc Khách hàng, Hợp đồng hoặc Audit", async () => {
  renderPage(baseDetail, ["PaymentSheet.Read"]);

  expect(await screen.findByText("HD-2026-SAOMAI")).toBeInTheDocument();
  expect(screen.getByText("Công ty CP Logistics Sao Mai")).toBeInTheDocument();
  expect(screen.queryByRole("link", { name: "HD-2026-SAOMAI" })).not.toBeInTheDocument();
  expect(
    screen.queryByRole("link", { name: "Công ty CP Logistics Sao Mai" }),
  ).not.toBeInTheDocument();
  expect(screen.queryByRole("link", { name: /Lịch sử thay đổi/ })).not.toBeInTheDocument();
});

it("chặn lý do ghi nhận sai lệch dưới 10 ký tự và gửi kèm Idempotency-Key khi hợp lệ", async () => {
  const user = userEvent.setup();
  renderPage();

  await user.click(await screen.findByRole("button", { name: "Ghi nhận sai lệch" }));
  const reasonBox = screen.getByLabelText("Lý do");
  await user.type(reasonBox, "sai sl");
  await user.click(screen.getByRole("button", { name: "Xác nhận" }));

  expect(await screen.findByText("Nhập lý do ít nhất 10 ký tự")).toBeInTheDocument();
  expect(api.post).not.toHaveBeenCalled();

  await user.clear(reasonBox);
  await user.type(reasonBox, "Thiếu 5 container 40 feet xếp dỡ ngày 25/08.");
  await user.click(screen.getByRole("button", { name: "Xác nhận" }));

  await waitFor(() =>
    expect(api.post).toHaveBeenCalledWith(
      `/v1/payment-sheets/${baseDetail.sheet.id}/request-correction`,
      {
        expectedVersion: 2,
        reason: "Thiếu 5 container 40 feet xếp dỡ ngày 25/08.",
      },
      expect.objectContaining({ headers: { "Idempotency-Key": expect.any(String) } }),
    ),
  );
});
