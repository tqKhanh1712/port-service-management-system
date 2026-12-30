import { useEffect, type ReactNode } from "react";
import { QueryClientProvider } from "@tanstack/react-query";
import { App as AntApp, ConfigProvider } from "antd";
import viVN from "antd/locale/vi_VN";
import dayjs from "dayjs";
import "dayjs/locale/vi";
import { AuthProvider } from "react-oidc-context";

import { theme } from "@/app/theme";
import { setupAuth, userManager } from "@/features/auth";
import { queryClient } from "@/shared/lib/queryClient";

dayjs.locale("vi");
setupAuth();

export function AppProviders({ children }: { children: ReactNode }) {
  useEffect(() => {
    const suppressAutofill = (event: Event) => {
      const target = event.target;
      if (!(target instanceof HTMLInputElement || target instanceof HTMLTextAreaElement)) return;
      if (
        target.type === "password" ||
        target.type === "file" ||
        target.type === "checkbox" ||
        target.type === "radio" ||
        target.dataset.pfNofill === "1"
      ) {
        return;
      }
      target.dataset.pfNofill = "1";
      target.setAttribute("autocomplete", "new-password");
      if (target.form && target.form.getAttribute("autocomplete") !== "off") {
        target.form.setAttribute("autocomplete", "off");
      }
      if (!target.getAttribute("name")) {
        target.setAttribute("name", `pf-nofill-${Math.random().toString(36).slice(2, 10)}`);
      }
    };
    document.addEventListener("pointerdown", suppressAutofill, true);
    document.addEventListener("focusin", suppressAutofill, true);
    return () => {
      document.removeEventListener("pointerdown", suppressAutofill, true);
      document.removeEventListener("focusin", suppressAutofill, true);
    };
  }, []);

  return (
    <AuthProvider userManager={userManager} skipSigninCallback>
      <ConfigProvider locale={viVN} theme={theme}>
        <AntApp>
          <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
        </AntApp>
      </ConfigProvider>
    </AuthProvider>
  );
}
