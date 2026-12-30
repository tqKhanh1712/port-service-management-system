export function documentQueryKeys(
  documentType: string,
  documentId: string,
): (readonly unknown[])[] {
  const signingKeys: (readonly unknown[])[] = [
    ["review-signing", documentType, documentId],
    ["signing", documentType, documentId],
  ];
  switch (documentType) {
    case "CONTRACT":
      return [["contract", documentId], ["contracts"], ["review-preview-contract", documentId], ...signingKeys];
    case "ADDENDUM":
      return [["addendum", documentId], ["review-preview-addendum", documentId], ...signingKeys];
    case "PRICE_LIST":
      return [
        ["price-list"],
        ["price-lists"],
        ["price-list-versions"],
        ["price-compare"],
        ["price-history"],
        ["resolve"],
        ["overlap-check"],
        ["global-reference"],
      ];
    case "PAYMENT_SHEET":
      return [
        ["billing"],
        ["review-preview-billing", documentId],
        ["review-preview-billing-pdf", documentId],
        ...signingKeys,
      ];
    default:
      return [];
  }
}
