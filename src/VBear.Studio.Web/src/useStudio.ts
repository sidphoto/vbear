import { useStudioContext } from "./studio/StudioProvider";

export type { BearView } from "./studio/state";

/** Bears, layout and the editor bear's jobs, kept current from the one shared hub connection. */
export function useStudio() {
  const { bears, layout, error, jobs, acceptJob, acceptLayout } = useStudioContext();
  return { bears, layout, error, jobs, acceptJob, acceptLayout };
}
