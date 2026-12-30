import { http } from "@/shared/lib/http";

export interface ReviewNote {
  id: string;
  documentType: "CONTRACT" | "ADDENDUM";
  documentId: string;
  sectionRef: string | null;
  content: string;
  authorId: string;
  authorName: string;
  resolved: boolean;
  resolvedBy: string | null;
  resolvedAt: string | null;
  createdAt: string;
}

function basePath(type: "CONTRACT" | "ADDENDUM", id: string) {
  return type === "CONTRACT" ? `/v1/contracts/${id}/review-notes` : `/v1/addenda/${id}/review-notes`;
}

export function fetchReviewNotes(
  type: "CONTRACT" | "ADDENDUM",
  id: string,
): Promise<ReviewNote[]> {
  return http.get<ReviewNote[]>(basePath(type, id)).then((res) => res.data);
}

export function addReviewNote(
  type: "CONTRACT" | "ADDENDUM",
  id: string,
  payload: { sectionRef?: string; content: string },
): Promise<ReviewNote> {
  return http.post<ReviewNote>(basePath(type, id), payload).then((res) => res.data);
}

export function toggleResolveReviewNote(
  type: "CONTRACT" | "ADDENDUM",
  id: string,
  noteId: string,
  resolved: boolean,
): Promise<ReviewNote> {
  return http
    .patch<ReviewNote>(`${basePath(type, id)}/${noteId}/resolve`, null, {
      params: { resolved },
    })
    .then((res) => res.data);
}
