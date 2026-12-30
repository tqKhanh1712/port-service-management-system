import { useRef } from "react";
import { useMutation, type UseMutationOptions } from "@tanstack/react-query";

import { errorCodeOf, statusOf } from "@/shared/lib/problem";

type Call<T> = { variables: T; key: string; payload: string };

/** Preserve the operation key after an ambiguous failure and across automatic retries. */
export function useDocumentMutation<TData, TVariables = void>(
  mutationFn: (variables: TVariables, key: string) => Promise<TData>,
  options: Pick<
    UseMutationOptions<TData, unknown, TVariables>,
    "onSuccess" | "onError" | "onSettled"
  > = {},
) {
  const pendingKeys = useRef(new Map<string, string>());
  const call = (variables: TVariables): Call<TVariables> => {
    const payload = JSON.stringify(variables) ?? "undefined";
    const key = pendingKeys.current.get(payload) ?? crypto.randomUUID();
    pendingKeys.current.set(payload, key);
    return { variables, key, payload };
  };
  const mutation = useMutation({
    mutationFn: async ({ variables, key, payload }: Call<TVariables>) => {
      try {
        const result = await mutationFn(variables, key);
        if (pendingKeys.current.get(payload) === key) pendingKeys.current.delete(payload);
        return result;
      } catch (error) {
        const status = statusOf(error);
        if (
          status &&
          status >= 400 &&
          status < 500 &&
          status !== 408 &&
          errorCodeOf(error) !== "SYS_IDEMPOTENCY_IN_PROGRESS" &&
          pendingKeys.current.get(payload) === key
        )
          pendingKeys.current.delete(payload);
        throw error;
      }
    },
    onSuccess: (data, input, result, context) =>
      options.onSuccess?.(data, input.variables, result, context),
    onError: (error, input, result, context) =>
      options.onError?.(error, input.variables, result, context),
    onSettled: (data, error, input, result, context) =>
      options.onSettled?.(data, error, input.variables, result, context),
    retry: (count, error) => errorCodeOf(error) === "SYS_IDEMPOTENCY_IN_PROGRESS" && count < 3,
    retryDelay: 1000,
  });
  return {
    ...mutation,
    variables: mutation.variables?.variables,
    mutate: (variables: TVariables) => mutation.mutate(call(variables)),
    mutateAsync: (variables: TVariables) => mutation.mutateAsync(call(variables)),
  };
}
