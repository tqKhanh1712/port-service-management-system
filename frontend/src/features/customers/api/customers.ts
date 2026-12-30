import { idempotencyHeader, ifMatchHeader } from "@/shared/hooks/useIdempotentMutation";
import { http } from "@/shared/lib/http";
import type { PageResponse } from "@/shared/types/api";

export type CustomerStatus = "ACTIVE" | "SUSPENDED";

export interface Representative {
  fullName: string | null;
  position: string | null;
}

export interface Contact {
  name: string | null;
  email: string | null;
  phone: string | null;
  role: string | null;
  primary: boolean;
}

export interface CustomerListItem {
  id: string;
  code: string;
  name: string;
  taxCode: string;
  address: string | null;
  status: CustomerStatus;
  ownerDepartmentId: string;
  createdAt: string;
  version: number;
}

export interface Customer {
  id: string;
  code: string;
  name: string;
  taxCode: string;
  address: string | null;
  representative: Representative | null;
  contacts: Contact[];
  status: CustomerStatus;
  statusReason: string | null;
  ownerDepartmentId: string;
  version: number;
  createdAt: string;
  updatedAt: string | null;

  allowedActions?: string[];
}

export interface CustomerPayload {
  name: string;
  address: string | null;
  representative: Representative | null;
  contacts: Contact[];
}

export interface CreateCustomerPayload extends CustomerPayload {
  taxCode: string;
}

export interface CustomerListParams {
  q?: string;
  status?: string;
  page: number;
  size: number;
}

export interface CustomerContractRow {
  contract: {
    id: string;
    number: string;
    title: string;
    status: string;
    effectiveFrom: string;
    effectiveTo: string;
    value: number | null;
    currency: string | null;
  };
  revision?: number;
  updatedAt?: string;
  workflow: {
    order: number | null;
    name: string | null;
    assignees: { id: string; fullName: string | null }[];
  } | null;
}

export interface CustomerPriceListRow {
  id: string;
  code: string;
  serviceType: string;
  name: string;
  listVersion: number;
  status: string;
  validFrom: string;
  validTo: string | null;
}

export function fetchCustomers(
  params: CustomerListParams,
): Promise<PageResponse<CustomerListItem>> {
  return http
    .get<PageResponse<CustomerListItem>>("/v1/customers", { params })
    .then((res) => res.data);
}

export function fetchCustomer(id: string): Promise<Customer> {
  return http.get<Customer>(`/v1/customers/${id}`).then((res) => res.data);
}

export function createCustomer(
  payload: CreateCustomerPayload,
  idempotencyKey: string,
): Promise<Customer> {
  return http
    .post<Customer>("/v1/customers", payload, idempotencyHeader(idempotencyKey))
    .then((res) => res.data);
}

export function updateCustomer(
  id: string,
  version: number,
  payload: CustomerPayload,
): Promise<Customer> {
  return http
    .put<Customer>(`/v1/customers/${id}`, payload, ifMatchHeader(version))
    .then((res) => res.data);
}

export function suspendCustomer(
  id: string,
  reason: string,
  idempotencyKey: string,
): Promise<Customer> {
  return http
    .post<Customer>(`/v1/customers/${id}/suspend`, { reason }, idempotencyHeader(idempotencyKey))
    .then((res) => res.data);
}

export function reactivateCustomer(
  id: string,
  reason: string,
  idempotencyKey: string,
): Promise<Customer> {
  return http
    .post<Customer>(`/v1/customers/${id}/reactivate`, { reason }, idempotencyHeader(idempotencyKey))
    .then((res) => res.data);
}

export function checkTaxCode(taxCode: string): Promise<{ taxCode: string; exists: boolean }> {
  return http
    .get<{ taxCode: string; exists: boolean }>("/v1/customers/check-tax-code", {
      params: { taxCode },
    })
    .then((res) => res.data);
}

// Customer-related reads belong to the C# Customer endpoints.
interface CustomerContractDto {
  id: string;
  number: string;
  title: string;
  status: string;
  effectiveFrom: string;
  effectiveTo: string;
}

type CustomerPriceListDto = Omit<CustomerPriceListRow, "listVersion"> & { version: number };

function contractRow(contract: CustomerContractDto): CustomerContractRow {
  return { contract: { ...contract, value: null, currency: null }, workflow: null };
}

export async function fetchCustomerContracts(
  customerId: string,
  params: { status?: string; page?: number; size?: number } = {},
): Promise<PageResponse<CustomerContractRow>> {
  // The suspend dialog needs complete status counts, independently of the preview page.
  if (params.status) {
    const { data } = await http.get<CustomerOverviewDto>(`/v1/customers/${customerId}/overview`);
    if (!data.contracts) throw new Error("Không tải được thống kê hợp đồng");
    return {
      items: data.contracts.items
        .filter((item) => item.status === params.status)
        .slice(0, params.size ?? 10)
        .map(contractRow),
      total: data.contracts.byStatus[params.status] ?? 0,
      page: 0,
      size: params.size ?? 10,
    };
  }
  const { data } = await http.get<PageResponse<CustomerContractDto>>(
    `/v1/customers/${customerId}/contracts`,
    {
      params: { page: params.page ?? 0, size: params.size ?? 10 },
    },
  );
  return { ...data, items: data.items.map(contractRow) };
}

export async function fetchCustomerPriceLists(
  customerId: string,
  page = 0,
): Promise<PageResponse<CustomerPriceListRow>> {
  const { data } = await http.get<PageResponse<CustomerPriceListDto>>(
    `/v1/customers/${customerId}/price-lists`,
    {
      params: { page, size: 10 },
    },
  );
  return { ...data, items: data.items.map((item) => ({ ...item, listVersion: item.version })) };
}

export interface OverviewWarning {
  code: string;
  documentType: string;
  documentId: string;
  reference: string;
  dueDate: string;
  daysLeft: number;
}

export interface OverviewContract {
  id: string;
  number: string;
  title: string;
  status: string;
  effectiveFrom: string;
  effectiveTo: string | null;
  value: number | null;
  currency: string | null;
}

export interface OverviewPriceList {
  id: string;
  code: string;
  serviceType: string;
  listVersion: number;
  status: string;
  validFrom: string;
  validTo: string | null;
}

export interface CustomerPaymentSheet {
  id: string;
  number: string;
  status: string;
  total: number;
  currency: string;
}

export interface CustomerPaymentsOverview {
  total: number;
  outstandingTotal: { amount: number; currency: string } | null;
  latest: CustomerPaymentSheet[];
}

export type CustomerSection = "contracts" | "priceLists" | "paymentSheets";
export interface RelatedIssue {
  section: CustomerSection;
  reason: "FORBIDDEN" | "TIMEOUT" | "UNAVAILABLE" | "NOT_FOUND";
}

export function fetchCustomerPaymentSheets(
  customerId: string,
  page = 0,
): Promise<PageResponse<CustomerPaymentSheet>> {
  return http
    .get<PageResponse<CustomerPaymentSheet>>(`/v1/customers/${customerId}/payment-sheets`, {
      params: { page, size: 10 },
    })
    .then((res) => res.data);
}

export interface CustomerOverview {
  customer: {
    id: string;
    code: string;
    name: string;
    taxCode: string;
    status: CustomerStatus;
    statusReason: string | null;
  };
  sections: {
    contracts?: {
      total: number;
      byStatus: Record<string, number>;
      items: OverviewContract[];
    } | null;
    priceLists?: { effective: OverviewPriceList[] } | null;
    paymentSheets: CustomerPaymentsOverview | null;
  };
  warnings: OverviewWarning[];
  issues: RelatedIssue[];
  unavailable?: string[];
}

interface CustomerOverviewDto {
  customer: CustomerOverview["customer"];
  contracts: {
    total: number;
    byStatus: Record<string, number>;
    items: CustomerContractDto[];
    expiringSoon: CustomerContractDto[];
  } | null;
  priceLists: { effective: CustomerPriceListDto[] } | null;
  paymentSheets: CustomerPaymentsOverview | null;
  warnings: string[];
  alerts?: OverviewWarning[];
}

export async function fetchCustomerOverview(id: string): Promise<CustomerOverview> {
  const { data } = await http.get<CustomerOverviewDto>(`/v1/customers/${id}/overview`);
  const today = new Intl.DateTimeFormat("sv-SE", { timeZone: "Asia/Ho_Chi_Minh" }).format(
    new Date(),
  );
  const issues: RelatedIssue[] = (["contracts", "priceLists", "paymentSheets"] as const)
    .filter((section) => data[section] == null)
    .map((section) => {
      const warning = data.warnings.find((value) => value.startsWith(section + ": "));
      const reason = warning?.slice(section.length + 2);
      return {
        section,
        reason: reason === "FORBIDDEN" || reason === "TIMEOUT" ? reason : "UNAVAILABLE",
      };
    });
  return {
    customer: data.customer,
    sections: {
      contracts: data.contracts
        ? {
            ...data.contracts,
            items: data.contracts.items.map((item) => ({ ...item, value: null, currency: null })),
          }
        : null,
      priceLists: data.priceLists
        ? {
            effective: data.priceLists.effective.map((item) => ({
              ...item,
              listVersion: item.version,
            })),
          }
        : null,
      paymentSheets: data.paymentSheets ?? null,
    },
    warnings:
      data.alerts ??
      (data.contracts?.expiringSoon ?? []).map((item) => ({
        code: "CONTRACT_EXPIRING",
        documentType: "CONTRACT",
        documentId: item.id,
        reference: item.number,
        dueDate: item.effectiveTo,
        daysLeft: Math.round((Date.parse(item.effectiveTo) - Date.parse(today)) / 86_400_000),
      })),
    issues,
    unavailable: ["contracts", "priceLists", "paymentSheets"].filter((section) =>
      data.warnings.some(
        (warning) => warning === `${section}: UNAVAILABLE` || warning === `${section}: TIMEOUT`,
      ),
    ),
  };
}
