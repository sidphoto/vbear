import { useEffect, useState } from "react";
import type { JobView } from "../contracts";
import { loadArtifactJson } from "../studio/api";
import { artifactKey, findArtifact } from "./data.ts";

export type ArtifactState<T> =
  | { state: "none" }
  | { state: "loading" }
  | { state: "unreadable" }
  | { state: "ready"; value: T };

/**
 * Reads one JSON file a bear wrote. It reads again whenever the file changed (a saved edit changes its size and the job's
 * update time). A file that is missing or does not look right is 「讀不到」, never a made-up value.
 */
export function useArtifactJson<T>(job: JobView | null, name: string, parse: (raw: unknown) => T | null): ArtifactState<T> {
  const key = artifactKey(job, name);
  const url = findArtifact(job, name)?.url ?? null;
  const [result, setResult] = useState<{ key: string; value: ArtifactState<T> } | null>(null);

  useEffect(() => {
    if (!url) return;
    let disposed = false;
    void loadArtifactJson(url).then((raw) => {
      if (disposed) return;
      const value = raw === null ? null : parse(raw);
      setResult({ key, value: value === null ? { state: "unreadable" } : { state: "ready", value } });
    });
    return () => {
      disposed = true;
    };
    // `parse` is a module-level function; the key says when the file changed.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key, url]);

  if (!url) return { state: "none" };
  return result && result.key === key ? result.value : { state: "loading" };
}
