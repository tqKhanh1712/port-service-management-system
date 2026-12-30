import { activeNavItem, NAVIGATION, visibleNavigation } from "./navigation";

const paths = (permissions: string[]) =>
  visibleNavigation(NAVIGATION, (permission) => permissions.includes(permission)).flatMap((group) =>
    group.items.map((item) => item.path),
  );

it("shows signing only for ESign.Read, independently of Contract.Read", () => {
  expect(paths(["ESign.Read"])).toContain("/esign");
  expect(paths(["Contract.Read"])).not.toContain("/esign");
  expect(paths([])).not.toContain("/esign");
});

it("requires ESign.Admin for the manual retry queue", () => {
  expect(paths(["ESign.Admin"])).toContain("/admin/signing-sessions");
  expect(paths(["ESign.Read"])).not.toContain("/admin/signing-sessions");
});

it("resolves signing menu titles without matching unrelated paths", () => {
  expect(activeNavItem("/esign")?.item.path).toBe("/esign");
  expect(activeNavItem("/admin/signing-sessions")?.item.path).toBe("/admin/signing-sessions");
  expect(activeNavItem("/esign-other")).toBeUndefined();
});
