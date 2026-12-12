import { useStudioContext } from "./studio/StudioProvider";

export type { BearView } from "./studio/state";

/** Bears and layout, kept current from the one shared hub connection. */
export function useStudio() {
  const { bears, layout, error, acceptLayout } = useStudioContext();
  return { bears, layout, error, acceptLayout };
}
