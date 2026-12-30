import { useEffect } from "react";
import { HubConnectionBuilder, LogLevel } from "@microsoft/signalr";
import { useQueryClient } from "@tanstack/react-query";
import { accessToken, renewToken } from "@/features/auth/oidc";

export function useNotificationRealtime(userId: string) {
  const queries = useQueryClient();
  useEffect(() => {
    let disposed = false;
    let retry: ReturnType<typeof setTimeout> | undefined;
    const base = (import.meta.env.VITE_API_BASE_URL ?? "/api").replace(/\/$/, "");
    const hubUrl = new URL(`${base}/v1/notifications/hub`, window.location.origin).href;
    const connection = new HubConnectionBuilder()
      .withUrl(hubUrl, {
        accessTokenFactory: async () => {
          let token = await accessToken();
          if (!token && (await renewToken())) token = await accessToken();
          if (!token) throw new Error("Authentication required");
          return token;
        },
      })
      .configureLogging(LogLevel.None)
      .withAutomaticReconnect()
      .build();
    const refresh = () => {
      if (!disposed) void queries.invalidateQueries({ queryKey: ["notifications", userId] });
    };
    connection.on("NotificationCreated", refresh);
    connection.onreconnected(refresh);
    const start = async () => {
      if (disposed) return;
      try {
        await connection.start();
        if (disposed) {
          await connection.stop();
          return;
        }
        refresh();
      } catch {
        // Automatic reconnect does not retry an initial start failure.
        // REST/polling remains active while reconnecting or unavailable.
        if (!disposed) retry = setTimeout(() => void start(), 5000);
      }
    };
    connection.onclose(() => {
      if (!disposed) retry = setTimeout(() => void start(), 5000);
    });
    void start();
    return () => {
      disposed = true;
      clearTimeout(retry);
      connection.off("NotificationCreated", refresh);
      void connection.stop();
    };
  }, [queries, userId]);
}
