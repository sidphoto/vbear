import { useEffect, useState } from "react";
import { HubConnectionBuilder, HubConnectionState } from "@microsoft/signalr";

import { HubEvents, type Heartbeat } from "./contracts";

export type { Heartbeat };

export type ConnectionStatus = "connecting" | "connected" | "reconnecting" | "disconnected";

/** Subscribes to the Host's /hubs/studio "Heartbeat" event and returns the latest beat. */
export function useHeartbeat() {
  const [beat, setBeat] = useState<Heartbeat | null>(null);
  const [status, setStatus] = useState<ConnectionStatus>("connecting");

  useEffect(() => {
    // StrictMode mounts, unmounts and remounts: ignore events from the connection that was torn down.
    let disposed = false;
    const connection = new HubConnectionBuilder()
      .withUrl("/hubs/studio")
      .withAutomaticReconnect()
      .build();

    connection.on(HubEvents.heartbeat, (b: Heartbeat) => {
      if (!disposed) setBeat(b);
    });
    connection.onreconnecting(() => {
      if (!disposed) setStatus("reconnecting");
    });
    connection.onreconnected(() => {
      if (!disposed) setStatus("connected");
    });
    connection.onclose(() => {
      if (!disposed) setStatus("disconnected");
    });

    connection
      .start()
      .then(() => {
        if (!disposed) setStatus("connected");
      })
      .catch(() => {
        if (!disposed) setStatus("disconnected");
      });

    return () => {
      disposed = true;
      if (connection.state !== HubConnectionState.Disconnected) void connection.stop();
    };
  }, []);

  return { beat, status };
}
