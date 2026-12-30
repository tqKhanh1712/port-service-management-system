import axios from "axios";

import { http } from "@/shared/lib/http";

export interface ContractPdf {
  content: Blob;
  draft: boolean;
  sha256: string;
  signed?: boolean;
}

export async function fetchDocumentPdf(path: string): Promise<ContractPdf> {
  try {
    const response = await http.get<Blob>(path, { responseType: "blob", timeout: 30_000 });
    const draft = response.headers["x-document-draft"];
    const sha256 = response.headers["x-document-sha256"];
    const signed = response.headers["x-document-signed"] === "true";
    if (
      (draft !== "true" && draft !== "false") ||
      typeof sha256 !== "string" ||
      !/^[a-f0-9]{64}$/i.test(sha256)
    )
      throw new Error("Phản hồi PDF thiếu thông tin xác thực bản nháp/bản chính.");
    return signed
      ? { content: response.data, draft: draft === "true", sha256, signed: true }
      : { content: response.data, draft: draft === "true", sha256 };
  } catch (error) {
    // Axios also returns application/problem+json as a Blob for PDF requests.
    if (axios.isAxiosError(error) && error.response?.data instanceof Blob) {
      try {
        error.response.data = JSON.parse(await error.response.data.text());
      } catch {
        // Keep the original HTTP failure if the server did not send JSON.
      }
    }
    throw error;
  }
}

export async function fetchSignedOrDocumentPdf(
  documentType: "CONTRACT" | "ADDENDUM",
  documentId: string,
  signingState: string | null | undefined,
  fallback: () => Promise<ContractPdf>,
): Promise<ContractPdf> {
  if (signingState === "SIGNED") {
    try {
      const { data } = await http.get<{
        items: { id: string; status: string; signedFileId: string | null }[];
      }>("/v1/signing-sessions", {
        params: { documentType, documentId, page: 0, size: 5 },
      });
      const signedSession = data.items.find((s) => s.status === "SIGNED" && s.signedFileId);
      if (signedSession) {
        return await fetchDocumentPdf(`/v1/signing-sessions/${signedSession.id}/files/signed/content`);
      }
    } catch {
      // Fallback to approved original PDF if signed session file is temporarily unavailable.
    }
  }
  return fallback();
}
