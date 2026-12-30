import { keepPreviousData, useQuery, useQueryClient } from "@tanstack/react-query";
import { useIdempotentMutation } from "@/shared/hooks/useIdempotentMutation";
import { billingApi, type CreateSheetInput } from "../api/billing";

export function usePaymentSheets(status: string | undefined, page: number, size: number) {
  return useQuery({queryKey: ["billing", "list", status, page, size],
    queryFn: () => billingApi.list(status, page, size), placeholderData: keepPreviousData});
}
export function useCreatePaymentSheet() {
  const cache = useQueryClient();
  return useIdempotentMutation((body: CreateSheetInput, key) => billingApi.create(body, key), {
    onSuccess: () => { void cache.invalidateQueries({queryKey: ["billing"]}); },
  });
}
