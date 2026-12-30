import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { AxiosError } from "axios";

import { renderWithProviders } from "@/test/render";
import { meFixture } from "@/test/fixtures";
import { todayIso } from "@/shared/lib/format";
import type { AddendumResponse } from "../api/addenda";
import type { AttachmentRef } from "../api/contracts";
import { contractEndingIn } from "../test/fixtures";
import { AddendumDrawer } from "./AddendumDrawer";
import { AttachmentsPanel } from "./AttachmentsPanel";

const api = vi.hoisted(() => ({
  updateAddendum: vi.fn(),
  submitAddendum: vi.fn(),
  uploadAttachment: vi.fn(),
}));
vi.mock("../api/addenda", async (original) => ({
  ...(await original<object>()),
  ...api,
  fetchAddenda: vi.fn(async () => []),
}));
vi.mock("../api/lookups", async (original) => ({
  ...(await original<object>()),
  ...api,
  fetchServices: vi.fn(async () => []),
  fetchServiceGroups: vi.fn(async () => []),
}));
const me = meFixture({ permissions: ["Contract.Read", "Addendum.Create", "Addendum.Submit"] });
const contract = contractEndingIn(25);
function addendum(): AddendumResponse {
  return {
    id: "add-id",
    contractId: contract.id,
    number: "PL-1",
    type: "PAYMENT_TERMS",
    effectiveFrom: todayIso(),
    changes: { paymentDays: 45, method: "BANK_TRANSFER", note: null },
    status: "DRAFT",
    revision: 0,
    submitterId: null,
    appliedAt: null,
    cancelReason: null,
    version: 2,
    createdAt: "2026-10-24T00:00:00Z",
    updatedAt: "2026-10-24T00:00:00Z",
    allowedActions: ["UPDATE", "SUBMIT"],
  };
}
function failure(code: string, detail: string) {
  return new AxiosError("fail", undefined, undefined, undefined, {
    status: 409,
    statusText: "Conflict",
    headers: {},
    config: {} as never,
    data: { errorCode: code, detail },
  });
}
beforeEach(() => vi.clearAllMocks());
async function review() {
  renderWithProviders(
    <AddendumDrawer open contract={contract} addendum={addendum()} onClose={() => undefined} />,
    { me },
  );
  await userEvent.click(await screen.findByRole("button", { name: "Xem lại ›" }));
  return screen.findByRole("button", { name: "Lưu & gửi duyệt" });
}

it("does not submit an old addendum when saving its new changes fails", async () => {
  api.updateAddendum.mockRejectedValue(
    failure("ADD_INVALID_STATE", "Effective date conflicts with another approved addendum"),
  );
  await userEvent.click(await review());
  expect(
    await screen.findByText("Effective date conflicts with another approved addendum"),
  ).toBeInTheDocument();
  expect(api.submitAddendum).not.toHaveBeenCalled();
});

it("retains the returned version when submit fails and the user edits then retries", async () => {
  api.updateAddendum
    .mockResolvedValueOnce({ ...addendum(), version: 3 })
    .mockResolvedValueOnce({ ...addendum(), version: 4 });
  api.submitAddendum
    .mockRejectedValueOnce(failure("ADD_INVALID_STATE", "Dependency unavailable"))
    .mockResolvedValueOnce({ workflow: { currentStep: null } });
  await userEvent.click(await review());
  await screen.findByText("Dependency unavailable");
  await userEvent.click(screen.getByRole("button", { name: "‹ Quay lại" }));
  await userEvent.click(await screen.findByRole("button", { name: "Xem lại ›" }));
  await userEvent.click(await screen.findByRole("button", { name: "Lưu & gửi duyệt" }));
  await waitFor(() => expect(api.submitAddendum).toHaveBeenCalledTimes(2));
  expect(api.updateAddendum.mock.calls[0][1]).toBe(2);
  expect(api.updateAddendum.mock.calls[1][1]).toBe(3);
});

it("does not offer submit from a form without Addendum.Submit permission", async () => {
  renderWithProviders(
    <AddendumDrawer open contract={contract} addendum={addendum()} onClose={() => undefined} />,
    { me: meFixture({ permissions: ["Contract.Read", "Addendum.Create"] }) },
  );
  await userEvent.click(await screen.findByRole("button", { name: "Xem lại ›" }));
  expect(await screen.findByRole("button", { name: "Lưu & gửi duyệt" })).toBeDisabled();
});

it("allows an XLSX attachment between 20 and 25 MB, and reports upload busy until completion", async () => {
  let resolve!: (file: AttachmentRef) => void;
  api.uploadAttachment.mockReturnValue(
    new Promise<AttachmentRef>((r) => {
      resolve = r;
    }),
  );
  const busy = vi.fn();
  const uploaded = vi.fn();
  const { container } = renderWithProviders(
    <AttachmentsPanel
      entityType="ADDENDUM"
      entityId="add-id"
      attachments={[]}
      canUpload
      onBusyChange={busy}
      onUploaded={uploaded}
    />,
  );
  const file = new File(["sheet"], "terms.xlsx", {
    type: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
  });
  Object.defineProperty(file, "size", { value: 24 * 1024 * 1024 });
  await userEvent.upload(container.querySelector('input[type="file"]') as HTMLInputElement, file);
  await waitFor(() => expect(busy).toHaveBeenCalledWith(true));
  const ref = { id: "file-id", fileName: "terms.xlsx" } as AttachmentRef;
  resolve(ref);
  await waitFor(() => expect(uploaded).toHaveBeenCalledWith(ref));
  expect(busy.mock.calls.at(-1)).toEqual([false]);
});

it("shows reload guidance for stale version and never submits after the failed PUT", async () => {
  api.updateAddendum.mockRejectedValue(failure("CTR_VERSION_CONFLICT", "Version changed"));
  await userEvent.click(await review());
  expect(await screen.findByRole("button", { name: "Reload" })).toBeInTheDocument();
  expect(api.submitAddendum).not.toHaveBeenCalled();
});


it("explains a blocked submit using the saved draft's reason", async () => {
  const detail = "Đã có phụ lục cùng loại giữ chỗ ngày hiệu lực này.";
  api.updateAddendum.mockResolvedValue({
    ...addendum(),
    allowedActions: ["UPDATE"],
    submitBlock: { errorCode: "ADD_INVALID_STATE", detail },
  });
  await userEvent.click(await review());
  expect(await screen.findByText(`Đã lưu nháp. ${detail}`)).toBeInTheDocument();
  expect(api.submitAddendum).not.toHaveBeenCalled();
});

it("keeps a negative price visible and blocks moving to review", async () => {
  const code = "STO-CONT-DAY";
  renderWithProviders(
    <AddendumDrawer
      open
      contract={{ ...contract, services: [{ serviceCode: code, mandatory: true, validFrom: null, sourceAddendumId: null }] }}
      addendum={{ ...addendum(), type: "PRICE_CHANGE", changes: { lines: [] } }}
      onClose={() => undefined}
    />,
    { me },
  );
  const price = await screen.findByRole("spinbutton", { name: `Đơn giá mới ${code}` });
  await userEvent.type(price, "-10000");
  await userEvent.click(screen.getByRole("button", { name: "Xem lại ›" }));
  expect(await screen.findByText("Đơn giá không được âm.")).toBeInTheDocument();
  expect(price).toHaveValue("-10000.00");
  expect(screen.queryByRole("button", { name: "Lưu & gửi duyệt" })).not.toBeInTheDocument();
});
