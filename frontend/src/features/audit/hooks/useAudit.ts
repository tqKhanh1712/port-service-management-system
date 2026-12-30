import { useMutation, useQuery } from "@tanstack/react-query";
import {
  fetchAuditEntry,
  fetchTimeline,
  searchAudit,
  verifyAuditChain,
  type AuditSearchParams,
} from "../api/audit";

export const auditKeys = {
  timeline: (rootType: string, rootId: string) => ["audit", "timeline", rootType, rootId] as const,
  search: (params: AuditSearchParams) => ["audit", "search", params] as const,
  entry: (id: number) => ["audit", "entry", id] as const,
};

export function useAuditTimeline(rootType: string | undefined, rootId: string | undefined, page = 1, size = 50) {
  return useQuery({
    queryKey: [...auditKeys.timeline(rootType ?? "", rootId ?? ""), page, size],
    queryFn: () => fetchTimeline(rootType!, rootId!, page, size),
    enabled: !!rootType && !!rootId,
  });
}

export function useAuditSearch(params: AuditSearchParams, enabled = true) {
  return useQuery({
    queryKey: auditKeys.search(params),
    queryFn: () => searchAudit(params),
    enabled,
  });
}

export function useAuditEntry(id: number | undefined) {
  return useQuery({
    queryKey: auditKeys.entry(id ?? 0),
    queryFn: () => fetchAuditEntry(id!),
    enabled: id !== undefined,
  });
}

export function useVerifyAuditChain() {
  return useMutation({
    mutationFn: ({ from, to }: { from: string; to: string }) => verifyAuditChain(from, to),
  });
}
