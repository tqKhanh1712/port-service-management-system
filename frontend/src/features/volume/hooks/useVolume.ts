import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useIdempotentMutation } from "@/shared/hooks/useIdempotentMutation";
import {
  batchRecords,
  confirmRecords,
  commitVolumeImport,
  deleteRecord,
  discardVolumeImport,
  acquireHold,
  createPeriod,
  fetchPeriods,
  fetchPeriod,
  fetchVolumeSummary,
  uploadVolumeImport,
  updateRecord,
  lockPeriod,
  signPeriod,
  releaseHold,
  reopenPeriod,
  fetchActiveContracts,
  type CreatePeriodRequest,
  type RecordRequest,
} from "../api/volume";

export function useActiveContracts(enabled = true) {
  return useQuery({
    queryKey: ["volume", "contracts"],
    queryFn: fetchActiveContracts,
    enabled,
    staleTime: 5 * 60_000,
  });
}

export const volumeKeys = {
  all: ["volume"] as const,
  period: (id: string) => ["volume", "period", id] as const,
  periods: (filters?: object) => ["volume", "periods", filters ?? {}] as const,
};

export function useVolumePeriods(filters?: { contractId?: string; status?: "OPEN" | "LOCKED" | "REOPENED" }) {
  return useQuery({
    queryKey: volumeKeys.periods(filters),
    queryFn: () => fetchPeriods(filters),
  });
}

export function useVolumePeriod(id: string | undefined) {
  return useQuery({
    queryKey: volumeKeys.period(id ?? ""),
    queryFn: () => fetchPeriod(id!),
    enabled: !!id,
    refetchOnWindowFocus: true,
  });
}

export function useCreateVolumePeriod() {
  const client = useQueryClient();
  return useIdempotentMutation(
    (input: CreatePeriodRequest, key) => createPeriod(input, key),
    { onSuccess: () => void client.invalidateQueries({ queryKey: volumeKeys.all }) },
  );
}

export function useBatchVolumeRecords(periodId: string) {
  const client = useQueryClient();
  return useIdempotentMutation(
    (records: RecordRequest[], key) => batchRecords(periodId, records, key),
    { onSuccess: () => void client.invalidateQueries({ queryKey: volumeKeys.period(periodId) }) },
  );
}

export function useConfirmVolumeRecords(periodId: string) {
  const client = useQueryClient();
  return useIdempotentMutation(
    (input: string[] | { recordIds?: string[]; note?: string } | undefined, key) => {
      const recordIds = Array.isArray(input) ? input : input?.recordIds;
      const note = Array.isArray(input) ? undefined : input?.note;
      return confirmRecords(periodId, recordIds, key, note);
    },
    {
      onSuccess: () => void client.invalidateQueries({ queryKey: volumeKeys.period(periodId) }),
    },
  );
}

export function useUpdateVolumeRecord(periodId: string) {
  const client = useQueryClient();
  return useIdempotentMutation((input: { recordId: string; record: Parameters<typeof updateRecord>[2]; version: number }, key) =>
    updateRecord(periodId, input.recordId, input.record, input.version, key), {
      onSuccess: () => void client.invalidateQueries({ queryKey: volumeKeys.period(periodId) }),
    });
}

export function useDeleteVolumeRecord(periodId: string) {
  const client = useQueryClient();
  return useIdempotentMutation((recordId: string, key) => deleteRecord(periodId, recordId, key), {
    onSuccess: () => void client.invalidateQueries({ queryKey: volumeKeys.period(periodId) }),
  });
}

export function useVolumeSummary(periodId: string, enabled = true) {
  return useQuery({ queryKey: [...volumeKeys.period(periodId), "summary"], queryFn: () => fetchVolumeSummary(periodId), enabled: !!periodId && enabled });
}

export function useUploadVolumeImport(periodId: string) {
  const client = useQueryClient();
  return useIdempotentMutation((file: File, key) => uploadVolumeImport(periodId, file, key), {
    onSuccess: () => void client.invalidateQueries({ queryKey: volumeKeys.period(periodId) }),
  });
}

export function useCommitVolumeImport(periodId: string) {
  const client = useQueryClient();
  return useIdempotentMutation((batchId: string, key) => commitVolumeImport(batchId, key), {
    onSuccess: () => void client.invalidateQueries({ queryKey: volumeKeys.period(periodId) }),
  });
}

export function useDiscardVolumeImport(periodId: string) {
  const client = useQueryClient();
  return useIdempotentMutation((batchId: string, key) => discardVolumeImport(batchId, key), {
    onSuccess: () => void client.invalidateQueries({ queryKey: volumeKeys.period(periodId) }),
  });
}

export function useLockVolumePeriod(periodId: string) {
  const client = useQueryClient();
  return useIdempotentMutation(
    (otpChallengeId: string | undefined, key) => lockPeriod(periodId, key, otpChallengeId),
    { onSuccess: () => void client.invalidateQueries({ queryKey: volumeKeys.period(periodId) }) },
  );
}

export function useSignVolumePeriod(periodId: string) {
  const client = useQueryClient();
  return useIdempotentMutation(
    (input: { note?: string; otpChallengeId?: string } | undefined, key) =>
      signPeriod(periodId, input?.note, key, input?.otpChallengeId),
    { onSuccess: () => void client.invalidateQueries({ queryKey: volumeKeys.period(periodId) }) },
  );
}

export function useReopenVolumePeriod(periodId: string) {
  const client = useQueryClient();
  return useIdempotentMutation(
    (reason: string, key) => reopenPeriod(periodId, reason, key),
    { onSuccess: () => void client.invalidateQueries({ queryKey: volumeKeys.period(periodId) }) },
  );
}

export function useAcquireVolumeHold(periodId: string) {
  const client = useQueryClient();
  return useIdempotentMutation(
    (input: { sheetId: string; expectedLockSeq: number }, key) =>
      acquireHold(periodId, input.sheetId, input.expectedLockSeq, key),
    { onSuccess: () => void client.invalidateQueries({ queryKey: volumeKeys.period(periodId) }) },
  );
}

export function useReleaseVolumeHold(periodId: string) {
  const client = useQueryClient();
  return useIdempotentMutation(
    (sheetId: string, key) => releaseHold(periodId, sheetId, key),
    { onSuccess: () => void client.invalidateQueries({ queryKey: volumeKeys.period(periodId) }) },
  );
}
