import { act, renderHook } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { AxiosError } from "axios";
import type { PropsWithChildren } from "react";

import { useDocumentMutation } from "./useDocumentMutation";

function wrapper({ children }: PropsWithChildren) {
  return <QueryClientProvider client={new QueryClient()}>{children}</QueryClientProvider>;
}

it("reuses the idempotency key after a lost response, then rotates after confirmed success", async () => {
  const call = vi
    .fn<(body: string, key: string) => Promise<string>>()
    .mockRejectedValueOnce(new AxiosError("Network error"))
    .mockResolvedValue("ok");
  const { result } = renderHook(() => useDocumentMutation(call), { wrapper });
  await act(async () => {
    await result.current.mutateAsync("body").catch(() => undefined);
  });
  act(() => result.current.reset());
  await act(async () => {
    await result.current.mutateAsync("body");
  });
  expect(call.mock.calls[0][1]).toBe(call.mock.calls[1][1]);
  await act(async () => {
    await result.current.mutateAsync("body");
  });
  expect(call.mock.calls[2][1]).not.toBe(call.mock.calls[1][1]);
});

it("uses a separate key for changed payload, without losing the unresolved original operation", async () => {
  const call = vi
    .fn<(body: string, key: string) => Promise<string>>()
    .mockRejectedValue(new AxiosError("Network error"));
  const { result } = renderHook(() => useDocumentMutation(call), { wrapper });
  for (const body of ["first", "changed", "first"])
    await act(async () => {
      await result.current.mutateAsync(body).catch(() => undefined);
    });
  expect(call.mock.calls[1][1]).not.toBe(call.mock.calls[0][1]);
  expect(call.mock.calls[2][1]).toBe(call.mock.calls[0][1]);
});

it("keeps the same key during an automatic in-progress retry", async () => {
  const error = new AxiosError("pending", undefined, undefined, undefined, {
    status: 409,
    statusText: "Conflict",
    config: {} as never,
    headers: {},
    data: { errorCode: "SYS_IDEMPOTENCY_IN_PROGRESS" },
  });
  const call = vi
    .fn<(body: string, key: string) => Promise<string>>()
    .mockRejectedValueOnce(error)
    .mockResolvedValue("ok");
  const { result } = renderHook(() => useDocumentMutation(call), { wrapper });
  await act(async () => {
    await result.current.mutateAsync("body");
  });
  expect(call).toHaveBeenCalledTimes(2);
  expect(call.mock.calls[0][1]).toBe(call.mock.calls[1][1]);
});
