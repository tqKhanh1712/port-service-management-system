import { http } from "@/shared/lib/http";
import { fetchCustomerOverview, fetchCustomerPriceLists } from "./customers";

const original = http.defaults.adapter;
afterEach(() => {
  http.defaults.adapter = original;
});

it("maps F02 overview DTO without parsing warning text or losing unavailable branches", async () => {
  http.defaults.adapter = async (config) => ({
    status: 200,
    statusText: "OK",
    headers: {},
    config,
    data: {
      customer: { id: "customer", status: "ACTIVE" },
      contracts: {
        total: 1,
        byStatus: { ACTIVE: 1 },
        items: [{ id: "contract", number: "HD-1", effectiveTo: "2026-12-01" }],
      },
      priceLists: { effective: [{ id: "price", version: 3 }] },
      paymentSheets: null,
      warnings: ["paymentSheets: UNAVAILABLE", "Hợp đồng HD-1 hết hạn trong 16 ngày"],
      alerts: [
        {
          code: "CONTRACT_EXPIRING",
          documentType: "CONTRACT",
          documentId: "contract",
          reference: "HD-1",
          dueDate: "2026-12-01",
          daysLeft: 16,
        },
      ],
    },
  });
  const view = await fetchCustomerOverview("customer");
  expect(view.sections.contracts?.total).toBe(1);
  expect(view.sections.priceLists?.effective[0].listVersion).toBe(3);
  expect(view.warnings[0].documentId).toBe("contract");
  expect(view.unavailable).toEqual(["paymentSheets"]);
});

it("uses the Customer-owned related-data route and maps price list version", async () => {
  let route: string | undefined;
  http.defaults.adapter = async (config) => {
    route = config.url;
    return {
      status: 200,
      statusText: "OK",
      headers: {},
      config,
      data: { items: [{ id: "price", version: 4 }], total: 1, page: 0, size: 50 },
    };
  };
  const page = await fetchCustomerPriceLists("customer");
  expect(route).toBe("/v1/customers/customer/price-lists");
  expect(page.items[0].listVersion).toBe(4);
});

it("does not convert transport errors or forbidden sections into empty successful data", async () => {
  http.defaults.adapter = async () => {
    throw new Error("Transport unavailable");
  };
  await expect(fetchCustomerOverview("customer")).rejects.toThrow("Transport unavailable");
  http.defaults.adapter = async (config) => ({
    status: 200,
    statusText: "OK",
    headers: {},
    config,
    data: {
      customer: { id: "customer" },
      contracts: null,
      priceLists: null,
      alerts: [],
      warnings: ["contracts: FORBIDDEN", "priceLists: TIMEOUT"],
    },
  });
  expect((await fetchCustomerOverview("customer")).unavailable).toEqual(["priceLists"]);
});
