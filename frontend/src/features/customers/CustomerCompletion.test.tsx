import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { AxiosError, type InternalAxiosRequestConfig } from "axios";
import { renderWithProviders } from "@/test/render";
import { meFixture } from "@/test/fixtures";
import { fetchCustomerOverview, type Customer, type RelatedIssue } from "./api/customers";
import { CustomerOverviewTab } from "./components/CustomerOverviewTab";
import { CustomerPaymentSheetsTab } from "./components/CustomerPaymentSheetsTab";
import { CustomerHistoryTab } from "./components/CustomerHistoryTab";
import { CustomerReasonModal } from "./components/CustomerReasonModal";
import { CustomerDetailPage } from "./pages/CustomerDetailPage";

const api = vi.hoisted(() => ({ get: vi.fn() }));
vi.mock("@/shared/lib/http", () => ({ http: api }));

const customer: Customer = {
  id: "c-1",
  code: "KH000123",
  name: "Khách hàng nghiệm thu",
  taxCode: "0101234567",
  address: null,
  status: "ACTIVE",
  ownerDepartmentId: meFixture().department!.id,
  version: 0,
  createdAt: "2026-11-15T00:00:00Z",
  updatedAt: null,
  representative: null,
  contacts: [],
  statusReason: null,
};
const sheet = { id: "p-1", number: "BTT-001", status: "ISSUED", total: 1200000, currency: "VND" };
function overview() {
  return {
    customer,
    contracts: { total: 2, byStatus: { ACTIVE: 2 }, items: [], expiringSoon: [] },
    priceLists: { effective: [] },
    paymentSheets: {
      total: 3,
      outstandingTotal: { amount: 1200000, currency: "VND" },
      latest: [sheet],
    },
    warnings: [] as string[],
  };
}
function problem(status: number) {
  const config = { headers: {} } as InternalAxiosRequestConfig;
  return new AxiosError(String(status), undefined, config, undefined, {
    status,
    statusText: "",
    headers: {},
    config,
    data: { status, errorCode: status === 503 ? "CUS_RELATED_DATA_UNAVAILABLE" : "AUTH_FORBIDDEN" },
  });
}
beforeEach(() => vi.resetAllMocks());

it("giữ đầy đủ dữ liệu thanh toán từ hợp đồng API", async () => {
  api.get.mockResolvedValue({ data: overview() });
  const result = await fetchCustomerOverview(customer.id);
  expect(result.sections.paymentSheets).toEqual(overview().paymentSheets);
  expect(result.issues).toEqual([]);
  renderWithProviders(<CustomerOverviewTab customerId={customer.id} />);
  expect(await screen.findByText("BTT-001")).toBeInTheDocument();
  expect(screen.getByText("Đã phát hành")).toBeInTheDocument();
  expect(screen.getByText("Tổng bảng thanh toán")).toBeInTheDocument();
  expect(screen.getByText("Giá trị chưa thanh toán")).toBeInTheDocument();
});

it.each([
  ["FORBIDDEN", "Bạn chưa có quyền xem bảng thanh toán."],
  ["TIMEOUT", "Tải bảng thanh toán mất quá nhiều thời gian. Các phần đã tải vẫn xem được."],
  ["UNAVAILABLE", "Dữ liệu bảng thanh toán hiện chưa khả dụng. Bạn có thể thử lại sau."],
] as const)("hiển thị đúng nhánh %s và vẫn giữ hợp đồng", async (reason, message) => {
  api.get.mockResolvedValue({
    data: { ...overview(), paymentSheets: null, warnings: [`paymentSheets: ${reason}`] },
  });
  renderWithProviders(<CustomerOverviewTab customerId={customer.id} />);
  expect(await screen.findByText(message)).toBeInTheDocument();
  expect(screen.getByText("Tổng hợp đồng")).toBeInTheDocument();
  expect(screen.queryByText("Chưa có bảng thanh toán.")).not.toBeInTheDocument();
  expect(screen.queryByText("Tổng bảng thanh toán")).not.toBeInTheDocument();
  expect(screen.queryByRole("button", { name: "Thử lại bảng thanh toán" }) !== null).toBe(
    reason !== "FORBIDDEN",
  );
});

it("khôi phục nhánh lỗi khi thử lại", async () => {
  api.get
    .mockResolvedValueOnce({
      data: { ...overview(), paymentSheets: null, warnings: ["paymentSheets: TIMEOUT"] },
    })
    .mockResolvedValue({ data: overview() });
  renderWithProviders(<CustomerOverviewTab customerId={customer.id} />);
  await userEvent.click(await screen.findByRole("button", { name: "Thử lại bảng thanh toán" }));
  expect(await screen.findByText("BTT-001")).toBeInTheDocument();
  expect(screen.queryByText("Tạm thời không tải được: Bảng thanh toán")).not.toBeInTheDocument();
});

it("không tự cộng các loại tiền khi tổng chung không có", async () => {
  api.get.mockResolvedValue({
    data: {
      ...overview(),
      paymentSheets: {
        total: 2,
        outstandingTotal: null,
        latest: [sheet, { ...sheet, id: "p-2", number: "BTT-USD", currency: "USD", total: 100 }],
      },
    },
  });
  renderWithProviders(<CustomerOverviewTab customerId={customer.id} />);
  expect(
    await screen.findByText("Không có tổng tiền chung; xem giá trị và loại tiền trên từng bảng."),
  ).toBeInTheDocument();
  expect(screen.getByText("BTT-USD")).toBeInTheDocument();
  expect(screen.getAllByText(/USD/).length).toBeGreaterThan(0);
});

it("phân biệt dữ liệu rỗng với dịch vụ chưa sẵn sàng", async () => {
  api.get.mockResolvedValue({
    data: { ...overview(), paymentSheets: { total: 0, outstandingTotal: null, latest: [] } },
  });
  renderWithProviders(<CustomerOverviewTab customerId={customer.id} />);
  expect(await screen.findByText("Chưa có bảng thanh toán.")).toBeInTheDocument();
  expect(screen.queryByText(/Dữ liệu bảng thanh toán hiện chưa khả dụng/)).not.toBeInTheDocument();
});

it("tab thanh toán thử lại sau 503 và phân trang từ 0", async () => {
  api.get.mockRejectedValueOnce(problem(503)).mockImplementation((_url, config) =>
    Promise.resolve({
      data: {
        total: 11,
        size: 10,
        page: config.params.page,
        items: [{ ...sheet, number: config.params.page === 1 ? "BTT-011" : "BTT-001" }],
      },
    }),
  );
  renderWithProviders(<CustomerPaymentSheetsTab customerId={customer.id} />);
  await userEvent.click(await screen.findByRole("button", { name: "Thử lại bảng thanh toán" }));
  expect(await screen.findByText("BTT-001")).toBeInTheDocument();
  await userEvent.click(screen.getByTitle("2"));
  expect(await screen.findByText("BTT-011")).toBeInTheDocument();
  expect(api.get).toHaveBeenLastCalledWith("/v1/customers/c-1/payment-sheets", {
    params: { page: 1, size: 10 },
  });
});

it("không hiện tab thanh toán hoặc quyền sửa khi chỉ đọc khác phòng", async () => {
  const me = meFixture({
    permissions: ["Customer.Read", "Customer.ReadAll", "Customer.Update", "Customer.Suspend"],
  });
  api.get.mockImplementation((url: string) =>
    Promise.resolve({
      data: url.endsWith("/overview")
        ? {
            ...overview(),
            contracts: null,
            priceLists: null,
            paymentSheets: null,
            warnings: ["contracts: FORBIDDEN", "priceLists: FORBIDDEN", "paymentSheets: FORBIDDEN"],
          }
        : { ...customer, ownerDepartmentId: "other-department" },
    }),
  );
  renderWithProviders(<CustomerDetailPage />, {
    me,
    route: "/customers/c-1",
    path: "/customers/:id",
  });
  await screen.findByRole("heading", { name: customer.name });
  expect(screen.queryByRole("button", { name: /Chỉnh sửa/ })).not.toBeInTheDocument();
  expect(screen.queryByRole("button", { name: "Thêm thao tác" })).not.toBeInTheDocument();
  expect(screen.queryByRole("tab", { name: "Bảng thanh toán" })).not.toBeInTheDocument();
  expect(api.get.mock.calls.some(([url]) => url.endsWith("/payment-sheets"))).toBe(false);
});

it("hiện tab thanh toán cho người có quyền và không gọi trước khi mở tab", async () => {
  api.get.mockImplementation((url: string) =>
    Promise.resolve({
      data: url.endsWith("/overview")
        ? overview()
        : url.endsWith("/payment-sheets")
          ? { items: [sheet], total: 1, page: 0, size: 10 }
          : customer,
    }),
  );
  renderWithProviders(<CustomerDetailPage />, {
    me: meFixture({ permissions: ["Customer.Read", "PaymentSheet.Read"] }),
    route: "/customers/c-1",
    path: "/customers/:id",
  });
  const tab = await screen.findByRole("tab", { name: "Bảng thanh toán" });
  expect(api.get.mock.calls.some(([url]) => url.endsWith("/payment-sheets"))).toBe(false);
  await userEvent.click(tab);
  await waitFor(() =>
    expect(api.get).toHaveBeenCalledWith("/v1/customers/c-1/payment-sheets", {
      params: { page: 0, size: 10 },
    }),
  );
});

it("lịch sử hiển thị trước/sau, người sửa và phân trang", async () => {
  api.get.mockImplementation((_url, config) =>
    Promise.resolve({
      data: {
        total: 11,
        size: 10,
        page: config.params.page,
        items: [
          {
            id: "h-" + config.params.page,
            action: "UPDATED",
            occurredAt: "2026-11-15T00:00:00Z",
            actorName: config.params.page === 0 ? "Nguyễn A" : "Nguyễn B",
            reason: null,
            before: { name: "Tên cũ" },
            after: { name: "Tên mới" },
            changedFields: ["name"],
          },
        ],
      },
    }),
  );
  renderWithProviders(<CustomerHistoryTab customerId={customer.id} />);
  expect(await screen.findByText(/Nguyễn A/)).toBeInTheDocument();
  await userEvent.click(screen.getByText("Xem nội dung trước / sau"));
  expect(await screen.findByText("Tên cũ")).toBeInTheDocument();
  expect(screen.getByText("Tên mới")).toBeInTheDocument();
  await userEvent.click(screen.getByTitle("2"));
  expect(await screen.findByText(/Nguyễn B/)).toBeInTheDocument();
  expect(api.get).toHaveBeenLastCalledWith("/v1/customers/c-1/history", {
    params: { page: 1, size: 10 },
  });
});

it("lý do kiểm độ dài sau trim và hỗ trợ tối đa 2000 ký tự như backend", async () => {
  const submit = vi.fn();
  renderWithProviders(
    <CustomerReasonModal
      open
      title="Tạm ngưng"
      description="Khách hàng"
      okText="Xác nhận"
      danger
      minLength={10}
      loading={false}
      placeholder="Lý do"
      onCancel={() => {}}
      onSubmit={submit}
    />,
  );
  const modal = screen.getByRole("dialog");
  const input = within(modal).getByLabelText("Lý do");
  const user = userEvent.setup({ delay: null });
  await user.type(input, "     ngắn     ");
  await user.click(within(modal).getByRole("button", { name: "Xác nhận" }));
  expect(await within(modal).findByText(/Lý do cần từ 10 đến/)).toBeInTheDocument();
  expect(submit).not.toHaveBeenCalled();
  expect(input).toHaveAttribute("maxlength", "2000");
  await user.clear(input);
  await user.type(input, "  Đã hoàn tất đối soát  ");
  await user.click(within(modal).getByRole("button", { name: "Xác nhận" }));
  await waitFor(() => expect(submit).toHaveBeenCalledWith("Đã hoàn tất đối soát"));
});

it.each(["contracts", "priceLists", "paymentSheets"] as const)(
  "nhánh %s thiếu dữ liệu luôn có trạng thái rõ ràng",
  async (section) => {
    api.get.mockResolvedValue({ data: { ...overview(), [section]: null } });
    const result = await fetchCustomerOverview(customer.id);
    expect(result.issues).toContainEqual({ section, reason: "UNAVAILABLE" } satisfies RelatedIssue);
  },
);
