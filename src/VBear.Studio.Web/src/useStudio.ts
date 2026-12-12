import { useEffect, useState } from "react";
import { HubConnectionBuilder, HubConnectionState } from "@microsoft/signalr";
import {
  HubEvents,
  type BearStateChanged,
  type BearSummary,
  type LayoutChanged,
  type StudioLayout,
} from "./contracts";

export interface StudioData {
  bears: BearSummary[] | null;
  layout: StudioLayout | null;
  error: string | null;
}

/** Loads bears and layout over REST, then keeps them current from BearStateChanged and LayoutChanged. */
export function useStudio(): StudioData {
  const [bears, setBears] = useState<BearSummary[] | null>(null);
  const [layout, setLayout] = useState<StudioLayout | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let disposed = false;
    const connection = new HubConnectionBuilder().withUrl("/hubs/studio").withAutomaticReconnect().build();

    connection.on(HubEvents.bearStateChanged, (c: BearStateChanged) => {
      if (disposed) return;
      setBears((prev) =>
        prev?.map((b) => (b.id === c.bearId ? { ...b, state: c.state, stateSince: c.utcTime } : b)) ?? prev,
      );
    });
    connection.on(HubEvents.layoutChanged, (e: LayoutChanged) => {
      if (disposed) return;
      setLayout((prev) => (prev && prev.revision >= e.revision ? prev : e.layout));
    });

    async function load() {
      try {
        const [b, l] = await Promise.all([fetch("/api/studio/bears"), fetch("/api/studio/layout")]);
        if (!b.ok || !l.ok) throw new Error(`HTTP ${b.status}/${l.status}`);
        const [bearList, layoutValue] = (await Promise.all([b.json(), l.json()])) as [BearSummary[], StudioLayout];
        if (disposed) return;
        setBears(bearList);
        setLayout((prev) => (prev && prev.revision >= layoutValue.revision ? prev : layoutValue));
        setError(null);
      } catch (e) {
        if (!disposed) setError(`讀不到辦公室資料（${e instanceof Error ? e.message : String(e)}）`);
      }
    }

    // Load after the hub is connected so no state change falls between the REST read and the subscription.
    connection
      .start()
      .catch(() => undefined)
      .then(load);
    connection.onreconnected(() => void load());

    return () => {
      disposed = true;
      if (connection.state !== HubConnectionState.Disconnected) void connection.stop();
    };
  }, []);

  return { bears, layout, error };
}
