import { idempotencyHeader } from "@/shared/hooks/useIdempotentMutation";
import { http } from "@/shared/lib/http";

export interface PricingAddendum {
  id: string;
  number: string;
  contractId: string;
  effectiveFrom: string;
  status: string;
  lines: { serviceCode: string; unitPrice: number; currency: string }[];
  pricing: {
    status: "APPLIED" | "NEEDS_ADJUSTMENT";
    errorCode: string | null;
    detail: string | null;
    priceListIds: string[];
  } | null;
}

export function fetchPriceAddenda(contractId: string): Promise<PricingAddendum[]> {
  return http.get("/v1/price-lists/addenda", { params: { contractId } }).then((res) => res.data);
}

export function applyPriceAddendum(id: string, key: string): Promise<void> {
  return http
    .post(`/v1/price-lists/addenda/${id}/apply`, null, idempotencyHeader(key))
    .then(() => undefined);
}
