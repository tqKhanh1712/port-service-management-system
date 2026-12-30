import { notificationLink } from "./notificationLink";
it("accepts verified review route and rejects unsafe/missing links", () => {
  const path = "/review/CONTRACT/0192f0a1-0000-7000-8000-000000000001";
  expect(notificationLink(path)).toBe(path);
  for (const link of [
    null,
    "https://example.com",
    "//example.com",
    "/unknown",
    "javascript:alert(1)",
    path.replace("CONTRACT", "%ZZ"),
  ])
    expect(notificationLink(link)).toBeNull();
});

it.each(["contracts", "pricing", "billing"])("allows only the exact internal %s detail path", (route) => {
  const id = "0192f0a1-0000-7000-8000-000000000001";
  const path = `/${route}/${id}`;
  expect(notificationLink(path)).toBe(path);
  for (const invalid of [
    `https://example.com${path}`,
    `//example.com${path}`,
    `${path}/edit`,
    `${path}/`,
    `${path}?tab=detail`,
    `${path}#detail`,
    `${path}\n`,
    `/${route}/../${id}`,
    `/${route}/%2f${id}`,
    `/${route}\\${id}`,
    `/${route}/------------------------------------`,
  ]) {
    expect(notificationLink(invalid)).toBeNull();
  }
});

it("allows only the exact internal signing administration path", () => {
  const path = "/admin/signing-sessions";
  expect(notificationLink(path)).toBe(path);
  for (const invalid of [
    `https://example.com${path}`,
    `//example.com${path}`,
    `${path}/`,
    `${path}?tab=pending`,
    `${path}#pending`,
    `${path}\n`,
    "/admin/%73igning-sessions",
  ]) expect(notificationLink(invalid)).toBeNull();
});
