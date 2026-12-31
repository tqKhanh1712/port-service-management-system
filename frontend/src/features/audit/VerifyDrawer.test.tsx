import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { renderWithProviders } from "@/test/render";

import type { VerifyResult } from "./api/audit";
import { VerifyDrawer } from "./pages/AuditTimelinePage";

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn() }));
vi.mock("@/shared/lib/http", () => ({ http: api }));

async function verify(result: VerifyResult) {
  api.post.mockResolvedValue({ data: result });
  renderWithProviders(<VerifyDrawer open onClose={() => undefined} />);
  await userEvent.click(screen.getByRole("button", { name: "Kiểm tra ngay" }));
}

beforeEach(() => vi.clearAllMocks());

it("confirms an intact log with the number of entries checked", async () => {
  await verify({ valid: true, checkedCount: 42 });
  expect(await screen.findByText(/Nhật ký toàn vẹn/)).toBeInTheDocument();
  expect(screen.getByText("Đã kiểm tra 42 bản ghi.")).toBeInTheDocument();
});

it("names the first altered entry with both hashes", async () => {
  await verify({
    valid: false,
    checkedCount: 7,
    firstBrokenId: 31,
    expectedHash: "aaa",
    actualHash: "bbb",
  });
  expect(await screen.findByText(/#31\. Kỳ vọng: aaa, thực tế: bbb/)).toBeInTheDocument();
});

it("says that the newest entry is missing when it was deleted", async () => {
  await verify({ valid: false, checkedCount: 7, firstBrokenId: 38, expectedHash: "ccc" });
  expect(await screen.findByText(/#38 không còn trong nhật ký/)).toBeInTheDocument();
});
