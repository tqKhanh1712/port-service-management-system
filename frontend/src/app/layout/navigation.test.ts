import { activeNavItem, NAVIGATION, visibleNavigation } from "./navigation";

const paths = (permissions: string[], roles?: string[]) =>
  visibleNavigation(NAVIGATION, (p) => permissions.includes(p), roles ? { roles } : undefined).flatMap((group) =>
    group.items.map((item) => item.path),
  );

describe("visibleNavigation", () => {
  it("chỉ hiện mục có quyền, ẩn nhóm rỗng", () => {
    expect(paths(["Contract.Read"])).toEqual(["/", "/contracts"]);
  });

  it("ẩn mục /contracts đối với vai trò Khai thác (OPERATIONS, OPERATIONS_LEAD), vẫn giữ /volume/contracts", () => {
    expect(paths(["Contract.Read", "Volume.Read"], ["OPERATIONS"])).toEqual([
      "/",
      "/volume/contracts",
      "/volume",
    ]);
    expect(paths(["Contract.Read", "Volume.Read"], ["OPERATIONS_LEAD"])).toEqual([
      "/",
      "/volume/contracts",
      "/volume",
    ]);
  });

  it("các vai trò khác có Contract.Read vẫn thấy /contracts bình thường", () => {
    expect(paths(["Contract.Read"], ["SALES"])).toContain("/contracts");
    expect(paths(["Contract.Read"], ["DIRECTOR"])).toContain("/contracts");
    expect(paths(["Contract.Read"], ["LEGAL"])).toContain("/contracts");
    expect(paths(["Contract.Read"], ["ACCOUNTANT"])).toContain("/contracts");
  });

  it("mục /volume/contracts chỉ hiển thị cho Khai thác (OPERATIONS, OPERATIONS_LEAD)", () => {
    expect(paths(["Volume.Read"], ["SALES"])).not.toContain("/volume/contracts");
    expect(paths(["Volume.Read"], ["SALES_MANAGER"])).not.toContain("/volume/contracts");
    expect(paths(["Volume.Read"], ["DIRECTOR"])).not.toContain("/volume/contracts");
    expect(paths(["Volume.Read"], ["ACCOUNTANT"])).not.toContain("/volume/contracts");

    expect(paths(["Volume.Read"], ["OPERATIONS"])).toContain("/volume/contracts");
    expect(paths(["Volume.Read"], ["OPERATIONS_LEAD"])).toContain("/volume/contracts");
  });

  it("admin thấy nhóm Quản trị, không thấy nghiệp vụ", () => {
    const visible = visibleNavigation(NAVIGATION, (p) =>
      [
        "User.Admin",
        "Role.Admin",
        "DocumentType.Admin",
        "Workflow.Admin",
        "Delegation.Manage",
      ].includes(p),
    );
    expect(visible.map((group) => group.key)).toEqual(["work", "admin"]);
  });

  it("outbox và job định kỳ chỉ hiện với System.Admin", () => {
    expect(paths(["User.Admin"])).not.toContain("/admin/outbox");
    expect(paths(["User.Admin"])).not.toContain("/admin/scheduler");
    expect(paths(["System.Admin"])).toEqual(["/", "/admin/outbox", "/admin/scheduler"]);
  });
});

describe("activeNavItem", () => {
  it.each([
    ["/", "/"],
    ["/contracts/123", "/contracts"],
    ["/admin/roles", "/admin/roles"],
    ["/account", "/account"],
    ["/contractsx", undefined],
  ])("%s → %s", (pathname, expected) => {
    expect(activeNavItem(pathname)?.item.path).toBe(expected);
  });
});
