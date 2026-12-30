import { idempotencyHeader } from "@/shared/hooks/useIdempotentMutation";
import { http } from "@/shared/lib/http";
import type { PageResponse } from "@/shared/types/api";

export interface PaymentSheet {
  id: string;
  number: string;
  kind: string;
  contractId: string;
  customerId: string;
  periodId: string;
  periodFrom: string;
  periodTo: string;
  volumeLockSeq: number;
  currency: string;
  status: string;
  subtotal: number;
  taxTotal: number;
  grandTotal: number;
  version: number;
  adjustmentEffect: "CREDIT" | "DEBIT" | null;
  adjustsSheetId: string | null;
  workflowInstanceId: string | null;
  signingSessionId: string | null;
  signedFileId: string | null;
}
export interface PaymentSheetLine {
  id: string;
  lineNo: number;
  serviceCode: string;
  serviceNameSnapshot: string;
  uomSnapshot: string;
  segmentFrom: string;
  segmentTo: string;
  actualQuantity: number;
  billedQuantity: number;
  unitPriceSnapshot: number;
  amount: number;
  taxRateSnapshot?: number;
  taxAmount: number;
  manualDelta: number;
  manualReason: string | null;
  adjustsLineId: string | null;
}
export interface PendingCorrection {
  reason: string;
  requestedBy: string | null;
  requestedAt: string;
}
export interface PaymentSheetDetail {
  contractNumber?: string | null;
  customerName?: string | null;
  createdByName?: string | null;
  reconciledByName?: string | null;
  pendingCorrection?: PendingCorrection | null;
  sheet: PaymentSheet;
  lines: PaymentSheetLine[];
}
export interface CreateSheetInput {
  contractId: string;
  periodId: string;
  periodFrom: string;
  periodTo: string;
  volumeLockSeq: number;
  lines: { serviceCode: string; from: string; to: string; quantity: number; priceListId: string }[];
}
export interface BillingCreateOptions {
  contracts: {
    id: string;
    number: string;
    title: string;
    customerName: string;
    effectiveFrom: string;
    effectiveTo: string;
    currency: string;
  }[];
  periods: {
    id: string;
    contractId: string;
    periodFrom: string;
    periodTo: string;
    lockSeq: number;
    status: string;
  }[];
  services: {
    code: string;
    name: string;
    uom: string;
    mandatory: boolean;
    priceListId: string;
    priceListCode: string;
    unitPrice: number;
    taxRate: number;
    segmentFrom: string;
    segmentTo: string;
  }[];
  volumes: {
    serviceCode: string;
    segmentFrom: string;
    segmentTo: string;
    quantity: number;
    billedQuantity: number;
    amount: number;
    taxAmount: number;
  }[];
}
const root = "/v1/payment-sheets";
export const billingApi = {
  action: (
    id: string,
    action: string,
    body: Record<string, unknown>,
    key: string,
    lineId?: string,
  ) =>
    (action === "edit"
      ? http.patch<PaymentSheetDetail>(`${root}/${id}/lines/${lineId}`, body)
      : http.post<PaymentSheetDetail>(`${root}/${id}/${action}`, body, idempotencyHeader(key))
    ).then((r) => r.data),
  pdf: (id: string) =>
    http.get<Blob>(`${root}/${id}/pdf`, { responseType: "blob" }).then((r) => r.data),
  signedOrOriginalPdf: async (sheet: Pick<PaymentSheet, "id" | "signingSessionId" | "signedFileId">) => {
    if (sheet.signingSessionId && sheet.signedFileId) {
      try {
        const res = await http.get<Blob>(
          `/v1/signing-sessions/${sheet.signingSessionId}/files/signed/content`,
          { responseType: "blob", timeout: 30_000 },
        );
        return res.data;
      } catch {
        // Fallback to generated sheet PDF if signed file is temporarily unavailable.
      }
    }
    return http.get<Blob>(`${root}/${sheet.id}/pdf`, { responseType: "blob" }).then((r) => r.data);
  },
  createOptions: (contractId?: string, periodId?: string) =>
    http
      .get<BillingCreateOptions>(`${root}/create-options`, { params: { contractId, periodId } })
      .then((r) => r.data),
  detail: (id: string) => http.get<PaymentSheetDetail>(`${root}/${id}`).then((r) => r.data),
  list: (status?: string, page = 0, size = 20) =>
    http
      .get<PageResponse<PaymentSheet>>(root, { params: { status, page, size } })
      .then((r) => r.data),
  create: (body: CreateSheetInput, key: string) =>
    http.post<PaymentSheetDetail>(root, body, idempotencyHeader(key)).then((r) => r.data),
};
