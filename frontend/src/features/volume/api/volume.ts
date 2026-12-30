import { http } from "@/shared/lib/http";
import { idempotencyHeader } from "@/shared/hooks/useIdempotentMutation";
import { SIGNING_OTP_HEADER } from "@/features/esign";

export type PeriodStatus = "OPEN" | "LOCKED" | "REOPENED";
export type VolumeRecordStatus = "PENDING_RECONCILE" | "CONFIRMED";
export type VolumeRecordSource = "MANUAL" | "IMPORT" | "API";
export type VolumeRecordKind = "REQUEST" | "ACTUAL";

export interface CreatePeriodRequest {
  contractId: string;
  customerId: string;
  periodFrom: string;
  periodTo: string;
}

export interface RecordRequest {
  serviceCode: string;
  occurredOn: string;
  quantity: number;
  customerReportedQuantity?: number | null;
  uom: string;
  source: VolumeRecordSource;
  importBatchId?: string;
  reference?: string;
  status: VolumeRecordStatus;
  note?: string;
  recordKind?: VolumeRecordKind;
  parentRecordId?: string;
}

export interface VolumeRecord extends Omit<RecordRequest, "parentRecordId"> {
  id: string;
  version?: number;
  recordKind?: VolumeRecordKind;
  parentRecordId?: string | null;
  createdBy?: string | null;
  createdByName?: string | null;
  createdAt?: string | null;
  reconciledBy?: string | null;
  reconciledByName?: string | null;
  reconciledAt?: string | null;
  reconcileNote?: string | null;
  discrepancy?: number | null;
  confirmedBy?: string | null;
  confirmedByName?: string | null;
  confirmedAt?: string | null;
}

export interface RecordPage {
  items: VolumeRecord[];
  page: number;
  size: number;
  total: number;
}

export interface VolumeSummary {
  periodId: string;
  status: PeriodStatus;
  lockSeq: number;
  services: { serviceCode: string; uom: string; total: number; daily: { date: string; quantity: number }[] }[];
}

export interface VolumeImportError {
  row: number;
  column?: string;
  field?: string;
  code: string;
  message: string;
  raw?: string;
  value?: string;
}

export interface VolumeImportBatch {
  id: string;
  periodId: string;
  fileName: string;
  sha256: string;
  status: "VALIDATED" | "FAILED" | "COMMITTED" | "DISCARDED";
  totalRows: number;
  errorRows: number;
  errors: VolumeImportError[];
  createdAt: string;
  committedAt?: string | null;
}

export interface BillingHold {
  periodId: string;
  sheetId: string;
  lockSeq: number;
  acquiredAt: string;
  releasedAt?: string | null;
}

export interface PeriodResponse {
  id: string;
  contractId: string;
  customerId: string;
  periodFrom: string;
  periodTo: string;
  status: PeriodStatus;
  lockSeq: number;
  lockedAt?: string | null;
  lockedBy?: string | null;
  lockedByName?: string | null;
  signedBy?: string | null;
  signedByName?: string | null;
  signedAt?: string | null;
  signatureHash?: string | null;
  discrepancyCount?: number;
  reopenCount?: number;
  lastReopenReason?: string | null;
  version?: number;
  records?: VolumeRecord[];
  pendingCount?: number;
  holds?: BillingHold[];
}

export type PeriodListItem = Pick<
  PeriodResponse,
  "id" | "contractId" | "customerId" | "periodFrom" | "periodTo" | "status" | "lockSeq"
> & { contractNumber?: string; customerName?: string };

export interface BatchResult {
  inserted: number;
  updated: number;
}

export interface ContractOption {
  contractId: string;
  contractNumber: string;
  customerId: string;
  customerName: string;
  effectiveFrom: string;
  effectiveTo: string;
}

export function fetchActiveContracts(): Promise<ContractOption[]> {
  return http.get<ContractOption[]>("/v1/volume-periods/contracts").then((res) => res.data);
}

export function fetchPeriod(id: string): Promise<PeriodResponse> {
  return http.get<PeriodResponse>(`/v1/volume-periods/${id}`).then((res) => res.data);
}

export function fetchPeriods(params?: {
  contractId?: string;
  status?: PeriodStatus;
}): Promise<PeriodListItem[]> {
  return http.get<PeriodListItem[]>("/v1/volume-periods", { params }).then((res) => res.data);
}

export function createPeriod(input: CreatePeriodRequest, key: string): Promise<PeriodResponse> {
  return http
    .post<PeriodResponse>("/v1/volume-periods", input, idempotencyHeader(key))
    .then((res) => res.data);
}

export function batchRecords(
  id: string,
  records: RecordRequest[],
  key: string,
): Promise<BatchResult> {
  return http
    .post<BatchResult>(`/v1/volume-periods/${id}/records:batch`, records, idempotencyHeader(key))
    .then((res) => res.data);
}

export function listRecords(id: string, params?: { serviceCode?: string; status?: VolumeRecordStatus; from?: string; to?: string; page?: number; size?: number }): Promise<RecordPage> {
  return http.get<RecordPage>(`/v1/volume-periods/${id}/records`, { params }).then((res) => res.data);
}

export function confirmRecords(id: string, recordIds: string[] | undefined, key: string, note?: string): Promise<{ confirmed: number }> {
  return http.post<{ confirmed: number }>(`/v1/volume-periods/${id}/records:confirm`, { recordIds, all: !recordIds?.length, note }, idempotencyHeader(key)).then((res) => res.data);
}

export function updateRecord(id: string, recordId: string, record: Omit<RecordRequest, "source" | "status">, version: number, key: string): Promise<VolumeRecord> {
  return http.put<VolumeRecord>(`/v1/volume-periods/${id}/records/${recordId}`, record, { headers: { ...idempotencyHeader(key).headers, "If-Match": `"${version}"` } }).then((res) => res.data);
}

export function deleteRecord(id: string, recordId: string, key: string): Promise<void> {
  return http.delete(`/v1/volume-periods/${id}/records/${recordId}`, idempotencyHeader(key)).then(() => undefined);
}

export function fetchVolumeSummary(id: string, granularity: "PERIOD" | "DAY" = "DAY"): Promise<VolumeSummary> {
  return http.get<VolumeSummary>(`/v1/volume-periods/${id}/summary`, { params: { granularity } }).then((res) => res.data);
}

export function uploadVolumeImport(id: string, file: File, key: string): Promise<VolumeImportBatch> {
  const form = new FormData();
  form.append("file", file);
  return http.post<VolumeImportBatch>(`/v1/volume-periods/${id}/imports`, form, idempotencyHeader(key)).then((res) => res.data);
}

export function commitVolumeImport(batchId: string, key: string): Promise<BatchResult> {
  return http.post<BatchResult>(`/v1/volume-imports/${batchId}/commit`, undefined, idempotencyHeader(key)).then((res) => res.data);
}

export function discardVolumeImport(batchId: string, key: string): Promise<void> {
  return http.post(`/v1/volume-imports/${batchId}/discard`, undefined, idempotencyHeader(key)).then(() => undefined);
}

export function lockPeriod(id: string, key: string, otpChallengeId?: string): Promise<PeriodResponse> {
  return http
    .post<PeriodResponse>(`/v1/volume-periods/${id}/lock`, undefined, {
      headers: {
        ...idempotencyHeader(key).headers,
        ...(otpChallengeId ? { [SIGNING_OTP_HEADER]: otpChallengeId } : {}),
      },
    })
    .then((res) => res.data);
}

export function signPeriod(
  id: string,
  note: string | undefined,
  key: string,
  otpChallengeId?: string,
): Promise<PeriodResponse> {
  return http
    .post<PeriodResponse>(
      `/v1/volume-periods/${id}/sign`,
      { note },
      {
        headers: {
          ...idempotencyHeader(key).headers,
          ...(otpChallengeId ? { [SIGNING_OTP_HEADER]: otpChallengeId } : {}),
        },
      },
    )
    .then((res) => res.data);
}

export function fetchVolumePeriodPdf(id: string): Promise<Blob> {
  return http
    .get<Blob>(`/v1/volume-periods/${id}/pdf`, { responseType: "blob" })
    .then((res) => res.data);
}

export function reopenPeriod(id: string, reason: string, key: string): Promise<PeriodResponse> {
  return http
    .post<PeriodResponse>(
      `/v1/volume-periods/${id}/reopen`,
      { reason },
      idempotencyHeader(key),
    )
    .then((res) => res.data);
}

export function acquireHold(
  periodId: string,
  sheetId: string,
  expectedLockSeq: number,
  key: string,
): Promise<void> {
  return http
    .post(`/v1/volume-periods/${periodId}/holds`, { sheetId, expectedLockSeq }, idempotencyHeader(key))
    .then(() => undefined);
}

export function releaseHold(periodId: string, sheetId: string, key: string): Promise<void> {
  return http
    .delete(`/v1/volume-periods/${periodId}/holds/${sheetId}`, idempotencyHeader(key))
    .then(() => undefined);
}
