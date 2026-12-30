import { AxiosError, type InternalAxiosRequestConfig } from "axios";

import { http, installHttpAuth } from "@/shared/lib/http";
import { errorCodeOf, errorMessage } from "@/shared/lib/problem";
import { contractFixture } from "../test/fixtures";
import { createContract, fetchContracts, fetchContractPdf, updateContract } from "./contracts";
import { createAddendum, fetchAddendumPdf, updateAddendum } from "./addenda";
import { uploadAttachment } from "./lookups";

const hash = "a".repeat(64);
let seen: InternalAxiosRequestConfig[];
const originalAdapter = http.defaults.adapter;

beforeEach(() => {
  seen = [];
  installHttpAuth(undefined);
  http.defaults.adapter = async (config) => {
    seen.push(config);
    return { status: 200, statusText: "OK", config, headers: {}, data: {} };
  };
});
afterEach(() => {
  http.defaults.adapter = originalAdapter;
  vi.unstubAllGlobals();
});

it("uses .NET routes, money payload, pagination and quoted optional If-Match", async () => {
  const c = contractFixture();
  const body = {
    customerId: c.customerId,
    title: c.title,
    effectiveFrom: c.effectiveFrom,
    effectiveTo: c.effectiveTo,
    value: c.value,
    paymentTerms: c.paymentTerms,
    serviceTerms: c.serviceTerms,
    services: [{ serviceCode: "A", mandatory: true }],
  };
  await createContract(body, "create-key");
  await updateContract(c.id, 7, body);
  await updateContract(c.id, null, body);
  await fetchContracts({ page: 0, size: 20, status: "APPROVED" });
  expect(seen[0].url).toBe("/v1/contracts");
  expect(seen[0].headers["Idempotency-Key"]).toBe("create-key");
  expect(JSON.parse(seen[0].data)).toEqual(body);
  expect(seen[1].headers["If-Match"]).toBe('"7"');
  expect(seen[2].headers["If-Match"]).toBeUndefined();
  expect(seen[3].params).toEqual({ page: 0, size: 20, status: "APPROVED" });
});

it("preserves addendum type/changes and multipart entityType/entityId/file", async () => {
  const body = {
    type: "EXTENSION" as const,
    effectiveFrom: "2026-11-01",
    changes: { newEffectiveTo: "2027-01-01" },
  };
  await createAddendum("contract-id", body, "add-key");
  await updateAddendum("add-id", 2, body);
  const file = new File(["PDF"], "terms.pdf", { type: "application/pdf" });
  await uploadAttachment("ADDENDUM", "add-id", file, "file-key");
  expect(seen[0].url).toBe("/v1/contracts/contract-id/addenda");
  expect(JSON.parse(seen[0].data)).toEqual(body);
  expect(seen[1].headers["If-Match"]).toBe('"2"');
  expect(seen[2].url).toBe("/v1/attachments");
  expect(seen[2].headers["Idempotency-Key"]).toBe("file-key");
  expect(seen[2].data.get("entityType")).toBe("ADDENDUM");
  expect(seen[2].data.get("entityId")).toBe("add-id");
  expect(seen[2].data.get("file").name).toBe("terms.pdf");
});

it.each([true, false])(
  "uses PDF response metadata, draft=%s, without reconstructing bytes",
  async (draft) => {
    const bytes = new Blob(["%PDF-original"], { type: "application/pdf" });
    http.defaults.adapter = async (config) => ({
      status: 200,
      statusText: "OK",
      config,
      headers: { "x-document-draft": String(draft), "x-document-sha256": hash },
      data: bytes,
    });
    const pdf = await fetchContractPdf("cancelled-contract");
    expect(pdf).toEqual({ content: bytes, draft, sha256: hash });
    expect(pdf.content).toBe(bytes);
  },
);

it("does not guess final/draft when PDF metadata is missing", async () => {
  await expect(fetchAddendumPdf("id")).rejects.toThrow("thiếu thông tin");
});

it("decodes a PDF Blob error so missing legacy artifact is visible, including correlation ID", async () => {
  const json = JSON.stringify({
    errorCode: "CTR_INVALID_STATE",
    detail: "Approved original is missing; reconcile legacy record",
    correlationId: "trace-42",
  });
  const blob = new Blob([json], { type: "application/problem+json" });
  // jsdom does not implement Blob.text; browsers do.
  Object.defineProperty(blob, "text", { value: async () => json });
  http.defaults.adapter = async (config) => {
    throw new AxiosError("Conflict", undefined, config, undefined, {
      status: 409,
      statusText: "Conflict",
      config,
      headers: { "content-type": "application/problem+json" },
      data: blob,
    });
  };
  const error = await fetchContractPdf("legacy").catch((error: unknown) => error);
  expect(errorCodeOf(error)).toBe("CTR_INVALID_STATE");
  expect(errorMessage(error)).toContain("reconcile legacy record");
  expect(errorMessage(error)).toContain("trace-42");
});
