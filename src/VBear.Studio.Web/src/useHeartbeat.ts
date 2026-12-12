import type { Heartbeat } from "./contracts";
import { useStudioContext, type ConnectionStatus } from "./studio/StudioProvider";

export type { Heartbeat, ConnectionStatus };

/** The latest Heartbeat and the state of the shared /hubs/studio connection. */
export function useHeartbeat() {
  const { beat, status } = useStudioContext();
  return { beat, status };
}
