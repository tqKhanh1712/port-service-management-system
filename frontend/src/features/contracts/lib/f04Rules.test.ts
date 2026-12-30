import { addendumActions } from "./addendumActions";
import { effectiveDateError, extensionEndError } from "./addendumDates";
import { addendumEligibility } from "./addendumEligibility";
import { contractSchema, toValues } from "./contractSchema";
import type { AddendumResponse } from "../api/addenda";
import { contractFixture } from "../test/fixtures";

it.each(["APPROVED", "APPLIED", "DRAFT"])(
  "does not invent actions for %s when the response lacks allowedActions",
  (status) => {
    expect(addendumActions({ status } as AddendumResponse)).toEqual([]);
  },
);
it("uses server actions even when its decision differs from status-only logic", () => {
  expect(
    addendumActions({ status: "DRAFT", allowedActions: ["UPDATE"] } as AddendumResponse),
  ).toEqual(["UPDATE"]);
});
it.each([
  [-30, true],
  [-31, false],
  [0, true],
  [90, true],
  [91, false],
])("checks actual extension date when status remains ACTIVE: %i", (days, allowed) => {
  expect(addendumEligibility("EXTENSION", "ACTIVE", days).allowed).toBe(allowed);
});
it("does not offer non-extension addenda after the contract end", () => {
  expect(addendumEligibility("PAYMENT_TERMS", "ACTIVE", -1).allowed).toBe(false);
});
it("rejects backdated addenda, permits today, and enforces non-extension bounds", () => {
  const check = (e: string) =>
    effectiveDateError("PAYMENT_TERMS", e, "2026-10-01", "2026-12-31", "2026-10-25");
  expect(check("2026-10-24")).toBeTruthy();
  expect(check("2026-10-25")).toBeUndefined();
  expect(check("2027-01-01")).toBeTruthy();
});
it("enforces continuous extension start, allows a genuine expired gap and validates new end", () => {
  expect(
    effectiveDateError("EXTENSION", "2026-11-02", "2026-01-01", "2026-10-31", "2026-10-25"),
  ).toBeTruthy();
  expect(
    effectiveDateError("EXTENSION", "2026-11-01", "2026-01-01", "2026-10-31", "2026-10-25"),
  ).toBeUndefined();
  expect(
    effectiveDateError("EXTENSION", "2026-11-20", "2026-01-01", "2026-10-31", "2026-11-20"),
  ).toBeUndefined();
  expect(extensionEndError("2026-11-19", "2026-10-31", "2026-11-20", "2026-11-20")).toBeTruthy();
  expect(extensionEndError("2026-11-20", "2026-10-31", "2026-11-20", "2026-11-20")).toBeUndefined();
});
it("keeps the existing currency when editing instead of changing it to VND", () => {
  expect(toValues(contractFixture({ value: { amount: 1, currency: "EUR" } })).currency).toBe("EUR");
});

it("rejects unsupported contract currencies before sending to the VND/USD backend", () => {
  const values = toValues(contractFixture());
  expect(contractSchema.safeParse({ ...values, currency: "EUR" }).success).toBe(false);
  expect(contractSchema.safeParse({ ...values, currency: "USD" }).success).toBe(true);
});
