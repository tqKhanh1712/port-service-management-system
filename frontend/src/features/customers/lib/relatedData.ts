import { statusOf } from "@/shared/lib/problem";
import type { RelatedIssue } from "../api/customers";

export function issueFromError(error: unknown): RelatedIssue["reason"] {
  const status = statusOf(error);
  if (status === 403) return "FORBIDDEN";
  if (status === 404) return "NOT_FOUND";
  return "UNAVAILABLE";
}
