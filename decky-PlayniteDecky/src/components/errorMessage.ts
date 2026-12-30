export function errorMessage(error: unknown): string {
  const message = (error as { message?: unknown } | null)?.message;
  // Never empty: an empty error would look like no error.
  return (typeof message === "string" ? message : String(error)) || "Something went wrong. Try again.";
}
