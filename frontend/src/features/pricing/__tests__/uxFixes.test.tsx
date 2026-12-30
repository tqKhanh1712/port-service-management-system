import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { Route, Routes } from "react-router-dom";

import { formatDate, todayIso } from "@/shared/lib/format";
import { meFixture } from "@/test/fixtures";
import { renderWithProviders } from "@/test/render";

import type { PriceListDetail, VersionItem } from "../api/priceLists";
import { CompareTable } from "../components/CompareTable";
import { NewVersionModal } from "../components/NewVersionModal";
import { ResolveTimeline } from "../components/ResolveTimeline";
import { CreatePriceListPage } from "../pages/CreatePriceListPage";
import { PriceListDetailPage } from "../pages/PriceListDetailPage";
import { PriceResolvePage } from "../pages/PriceResolvePage";

const mocks = vi.hoisted(() => ({
  fetchPriceList: vi.fn(),
  fetchComparison: vi.fn(),
  fetchInstances: vi.fn(),
  fetchContract: vi.fn(),
  resolvePrices: vi.fn(),
}));

vi.mock("@/features/catalog/api/catalog", async (importOriginal) => ({
  ...(await importOriginal<object>()),
  fetchServiceGroups: vi.fn(() => Promise.resolve([])),
  fetchServices: vi.fn(() => Promise.resolve([])),
}));

vi.mock("@/features/pricing/api/priceLists", async (importOriginal) => ({
  ...(await importOriginal<object>()),
  fetchPriceList: mocks.fetchPriceList,
  fetchVersions: vi.fn(() => Promise.resolve([])),
  fetchComparison: mocks.fetchComparison,
  resolvePrices: mocks.resolvePrices,
  checkOverlap: vi.fn(() => Promise.resolve({ ok: true, conflicts: [] })),
  fetchResolverPriority: vi.fn(() => Promise.resolve([])),
}));

vi.mock("@/features/pricing/api/targets", () => ({
  searchCustomers: vi.fn(() => Promise.resolve([])),
  fetchCustomer: vi.fn(() => Promise.resolve({ id: "c1", code: "KH1", name: "Cty Biển Xanh" })),
  searchContracts: vi.fn(() => Promise.resolve([])),
  fetchContract: mocks.fetchContract,
}));

vi.mock("@/features/workflow/api/workflow", async (importOriginal) => ({
  ...(await importOriginal<object>()),
  fetchInstancesOfDocument: mocks.fetchInstances,
}));

const SALES = meFixture({
  username: "sales01",
  roles: ["SALES"],
  permissions: ["PriceList.Read", "PriceList.Create", "PriceList.Submit"],
});

function priceList(overrides: Partial<PriceListDetail> = {}): PriceListDetail {
  return {
    id: "p1",
    code: "BG-2026-000123",
    scope: "CUSTOMER",
    scopeId: "c1",
    serviceType: "STORAGE",
    name: "Giá lưu bãi Biển Xanh",
    listVersion: 1,
    revisionNumber: 0,
    currency: "VND",
    status: "DRAFT",
    validFrom: "2020-01-01",
    validTo: null,
    usedInBilling: false,
    billedThrough: null,
    previousVersionId: null,
    supersededById: null,
    sourceAddendumId: null,
    ownerDepartmentId: SALES.department!.id,
    note: null,
    version: 3,
    createdAt: "2026-10-01T00:00:00Z",
    updatedAt: null,
    lines: [
      {
        serviceCode: "STO-CONT-DAY",
        serviceName: "Lưu bãi cont khô",
        unitPrice: 85000,
        uom: "CONT_DAY",
        minQty: 0,
        note: null,
      },
    ],
    workflow: null,
    ...overrides,
  };
}

function renderDetail(detail: PriceListDetail, route = "/pricing/p1") {
  mocks.fetchPriceList.mockResolvedValue(detail);
  return renderWithProviders(
    <Routes>
      <Route path="/pricing/:id" element={<PriceListDetailPage />} />
    </Routes>,
    { route, me: SALES },
  );
}

beforeEach(() => {
  mocks.fetchContract.mockResolvedValue(null);
  mocks.fetchInstances.mockResolvedValue([]);
  mocks.fetchComparison.mockResolvedValue({ left: {}, right: {}, lines: [], headerChanges: {} });
});

describe("UX-02: không gửi duyệt khi dòng giá đang sửa dở", () => {
  it("khóa nút gửi khi mở phần sửa và mở lại sau khi hủy", async () => {
    const user = userEvent.setup();
    renderDetail(priceList());
    expect(await screen.findByRole("button", { name: "Gửi duyệt" })).toBeEnabled();
    await user.click(screen.getByRole("button", { name: /Sửa dòng giá/ }));
    expect(screen.getByRole("button", { name: "Gửi duyệt" })).toBeDisabled();
    await user.click(screen.getByRole("button", { name: "Hủy" }));
    expect(screen.getByRole("button", { name: "Gửi duyệt" })).toBeEnabled();
  });

  it("bỏ qua ?editLines=1 với bảng giá không được sửa", async () => {
    renderDetail(
      priceList({ status: "EFFECTIVE", allowedActions: ["NEW_VERSION"] }),
      "/pricing/p1?editLines=1",
    );
    await screen.findByText("BG-2026-000123 · v1");
    expect(screen.queryByRole("button", { name: "Lưu dòng giá" })).not.toBeInTheDocument();
  });
});

describe("UX-04: bảng giá bị trả về", () => {
  it("hiện banner kèm nhận xét dù revisionNumber vẫn bằng 0", async () => {
    mocks.fetchInstances.mockResolvedValue([
      {
        id: "w1",
        documentType: "PRICE_LIST",
        documentId: "p1",
        status: "REVISION_REQUESTED",
        steps: [],
        history: [
          {
            action: "REQUEST_REVISION",
            at: "2026-12-24T09:40:00Z",
            comment: "Giá cont 20 chưa đúng",
            user: { id: "u2", fullName: "Trần Thị Bình" },
          },
        ],
      },
    ]);
    renderDetail(priceList());
    expect(await screen.findByText("Bảng giá được trả về để sửa")).toBeInTheDocument();
    expect(screen.getAllByText(/Giá cont 20 chưa đúng/).length).toBeGreaterThan(0);
    expect(screen.getByRole("button", { name: "Gửi lại" })).toBeInTheDocument();
  });

  it("không hiện banner với bản nháp chưa từng gửi", async () => {
    renderDetail(priceList());
    expect(await screen.findByRole("button", { name: "Gửi duyệt" })).toBeInTheDocument();
    expect(screen.queryByText("Bảng giá được trả về để sửa")).not.toBeInTheDocument();
  });
});

describe("UX-01: so sánh phiên bản", () => {
  it("hiện tên và ghi chú nguyên văn, chỉ định dạng ngày cho trường ngày", async () => {
    mocks.fetchComparison.mockResolvedValue({
      left: { listVersion: 1 },
      right: { listVersion: 2 },
      headerChanges: {
        name: ["Giá 2026 (v1)", "Giá 2026 (v2)"],
        note: [null, "Từ 15/09"],
        validTo: ["2026-09-14", null],
      },
      lines: [
        { serviceCode: "STO-CONT-DAY", left: 100, right: 100, deltaPct: 0, change: "CHANGED" },
      ],
    });
    const versions = [
      { id: "a", listVersion: 1, code: "BG-1" },
      { id: "b", listVersion: 2, code: "BG-2" },
    ] as VersionItem[];
    renderWithProviders(
      <CompareTable versions={versions} left="a" right="b" onChange={vi.fn()} currency="VND" />,
      { me: SALES },
    );
    expect(await screen.findByText("Tên: Giá 2026 (v1) → Giá 2026 (v2)")).toBeInTheDocument();
    expect(screen.getByText("Ghi chú: (trống) → Từ 15/09")).toBeInTheDocument();
    expect(screen.getByText("Hiệu lực đến: 14/09/2026 → không thời hạn")).toBeInTheDocument();
    expect(screen.getByText("Đổi điều kiện")).toBeInTheDocument();
    expect(screen.queryByText(/Invalid Date/)).not.toBeInTheDocument();
  });
});

describe("UX-21: ngày mặc định của phiên bản mới", () => {
  it.each([
    ["hôm nay khi nằm trong kỳ", null, formatDate(todayIso())],
    ["ngày sớm nhất khi bản trước đã hết kỳ", "2020-12-31", "02/01/2020"],
  ])("điền sẵn %s", async (_, validTo, expected) => {
    renderWithProviders(
      <NewVersionModal base={priceList({ status: "EFFECTIVE", validTo })} onClose={vi.fn()} />,
      { me: SALES },
    );
    expect(await screen.findByLabelText("Hiệu lực từ")).toHaveValue(expected);
  });
});

describe("UX-06: lỗi form tạo bảng giá", () => {
  it("hiện thông báo chung kèm lỗi từng ô", async () => {
    renderWithProviders(<CreatePriceListPage />, { route: "/pricing/new", me: SALES });
    await userEvent.click(await screen.findByRole("button", { name: "Lưu nháp" }));
    expect(await screen.findByText(/Còn thông tin chưa hợp lệ/)).toBeInTheDocument();
    expect(screen.getByText("Vui lòng nhập tên bảng giá")).toBeInTheDocument();
  });
});

describe("UX-08: tra giá áp dụng", () => {
  const renderResolve = (permissions: string[]) => {
    mocks.fetchContract.mockResolvedValue({
      id: "k1",
      number: "HD-1",
      title: "HĐ",
      status: "ACTIVE",
      effectiveFrom: "2026-01-01",
      effectiveTo: "2026-12-31",
      services: [{ serviceCode: "TRUCK-TRIP", mandatory: false }],
    });
    mocks.resolvePrices.mockResolvedValue({
      segments: [],
      gaps: [{ serviceCode: "TRUCK-TRIP", from: "2026-10-01", to: "2026-10-31" }],
    });
    renderWithProviders(<PriceResolvePage />, {
      route: "/pricing/resolve?contractId=k1&from=2026-10-01&to=2026-10-31&run=1",
      path: "/pricing/resolve",
      me: meFixture({ permissions }),
    });
  };

  it("không lộ mã lỗi và ẩn nút tạo khi thiếu quyền", async () => {
    renderResolve(["PriceList.Read"]);
    expect(await screen.findByText(/1 dịch vụ thiếu giá trong kỳ/)).toBeInTheDocument();
    expect(screen.queryByText(/PAY_PRICE_NOT_FOUND/)).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Tạo bảng giá HĐ" })).not.toBeInTheDocument();
  });

  it("ghi chữ phụ lục thay cho emoji", () => {
    renderWithProviders(
      <ResolveTimeline
        from="2026-10-01"
        to="2026-10-31"
        serviceCodes={["TRUCK-TRIP"]}
        result={{
          gaps: [],
          segments: [
            {
              serviceCode: "TRUCK-TRIP",
              from: "2026-10-01",
              to: "2026-10-31",
              unitPrice: 1000,
              currency: "VND",
              uom: "TRIP",
              minQty: 0,
              priceListId: "p1",
              priceListVersion: 2,
              scope: "CONTRACT",
              sourceAddendumId: "a1",
            },
          ],
        }}
      />,
      { me: SALES },
    );
    expect(screen.getByRole("button", { name: /Hợp đồng v2 \(phụ lục\)/ })).toBeInTheDocument();
  });
});
