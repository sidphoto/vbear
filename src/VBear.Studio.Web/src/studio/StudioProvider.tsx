import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from "react";
import { HubConnectionBuilder, HubConnectionState } from "@microsoft/signalr";
import {
  HubEvents,
  HubMethods,
  type BearStateChanged,
  type HandoffAcknowledged,
  type Heartbeat,
  type JobView,
  type LayoutChanged,
  type StudioLayout,
} from "./../contracts";
import { loadJobs, loadStudio } from "./api";
import { applyJob, applyJobsSnapshot } from "./jobs";
import {
  applyBearEvent,
  applyBearsSnapshot,
  applyHandoffAck,
  bearViews,
  emptyBearsModel,
  newerLayout,
  type BearView,
} from "./state";

export type ConnectionStatus = "connecting" | "connected" | "reconnecting" | "disconnected";

export interface StudioContextValue {
  beat: Heartbeat | null;
  status: ConnectionStatus;
  bears: BearView[] | null;
  layout: StudioLayout | null;
  error: string | null;
  /** Jobs of every bear (a job moves between bears, `bearId` is its holder), newest first (pushed by the server; a full read after connecting and reconnecting). */
  jobs: JobView[];
  /** Take a job the server just returned (an upload's answer), unless we already have a newer copy. */
  acceptJob: (job: JobView) => void;
  /** Take a layout the server just returned (for example after a move), unless ours is already newer. */
  acceptLayout: (layout: StudioLayout) => void;
}

const StudioContext = createContext<StudioContextValue | null>(null);

/**
 * Owns the single /hubs/studio connection for the whole page: heartbeat, layout and bear events all arrive on it.
 * REST is read after the hub is up and again after every reconnect. A snapshot never overwrites newer pushed state.
 */
export function StudioProvider({ children }: { children: ReactNode }) {
  const [beat, setBeat] = useState<Heartbeat | null>(null);
  const [status, setStatus] = useState<ConnectionStatus>("connecting");
  const [model, setModel] = useState(emptyBearsModel);
  const [layout, setLayout] = useState<StudioLayout | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [jobs, setJobs] = useState<JobView[]>([]);
  const [now, setNow] = useState(() => Date.now());

  useEffect(() => {
    // StrictMode mounts, unmounts and remounts: ignore everything from a connection that was torn down.
    let disposed = false;
    const connection = new HubConnectionBuilder().withUrl("/hubs/studio").withAutomaticReconnect().build();

    connection.on(HubEvents.heartbeat, (b: Heartbeat) => {
      if (!disposed) setBeat(b);
    });
    connection.on(HubEvents.bearStateChanged, (c: BearStateChanged) => {
      if (disposed) return;
      const t = Date.now();
      setModel((m) => applyBearEvent(m, c, t));
      setNow(t);
    });
    connection.on(HubEvents.handoffAcknowledged, (a: HandoffAcknowledged) => {
      if (disposed) return;
      const t = Date.now();
      setModel((m) => applyHandoffAck(m, a, t));
      setNow(t);
    });
    connection.on(HubEvents.jobChanged, (j: JobView) => {
      if (!disposed) setJobs((prev) => applyJob(prev, j));
    });
    connection.on(HubEvents.layoutChanged, (e: LayoutChanged) => {
      if (!disposed) setLayout((prev) => newerLayout(prev, e.layout));
    });

    async function load() {
      try {
        const data = await loadStudio();
        if (disposed) return;
        setModel((m) => applyBearsSnapshot(m, data.bears));
        setLayout((prev) => newerLayout(prev, data.layout));
        setNow(Date.now());
        setError(null);
      } catch (e) {
        if (!disposed) setError(`讀不到辦公室資料（${e instanceof Error ? e.message : String(e)}）`);
      }
    }

    async function loadJobList() {
      const list = await loadJobs();
      if (!disposed && list) setJobs((prev) => applyJobsSnapshot(prev, list));
    }

    // Tell the server whether this page is on screen, so it can slow its timers when nobody is looking.
    const reportVisibility = () => {
      if (disposed || connection.state !== HubConnectionState.Connected) return;
      connection.invoke(HubMethods.reportVisibility, !document.hidden).catch(() => {
        /* a missed report only means the server keeps its normal pace */
      });
    };
    document.addEventListener("visibilitychange", reportVisibility);

    connection.onreconnecting(() => {
      if (!disposed) setStatus("reconnecting");
    });
    connection.onreconnected(() => {
      if (disposed) return;
      setStatus("connected");
      reportVisibility();
      void load();
      void loadJobList();
    });
    connection.onclose(() => {
      if (!disposed) setStatus("disconnected");
    });

    // Load after the hub is connected so no change falls between the REST read and the subscription.
    connection
      .start()
      .then(() => {
        if (!disposed) setStatus("connected");
        reportVisibility();
      })
      .catch(() => {
        if (!disposed) setStatus("disconnected");
      })
      .then(load)
      .then(loadJobList);

    return () => {
      disposed = true;
      document.removeEventListener("visibilitychange", reportVisibility);
      if (connection.state !== HubConnectionState.Disconnected) void connection.stop();
    };
  }, []);

  // "收到！" is shown for the two seconds the server names: wake up once when the soonest one runs out.
  useEffect(() => {
    const future = Object.values(model.ackUntil).filter((t) => t > Date.now());
    if (future.length === 0) return;
    const timer = setTimeout(() => setNow(Date.now()), Math.min(...future) - Date.now() + 30);
    return () => clearTimeout(timer);
  }, [model.ackUntil, now]);

  const acceptJob = useCallback((job: JobView) => setJobs((prev) => applyJob(prev, job)), []);
  const acceptLayout = useCallback((next: StudioLayout) => setLayout((prev) => newerLayout(prev, next)), []);
  const bears = useMemo(() => bearViews(model, now), [model, now]);
  const value = useMemo(
    () => ({ beat, status, bears, layout, error, jobs, acceptJob, acceptLayout }),
    [beat, status, bears, layout, error, jobs, acceptJob, acceptLayout],
  );
  return <StudioContext.Provider value={value}>{children}</StudioContext.Provider>;
}

export function useStudioContext(): StudioContextValue {
  const ctx = useContext(StudioContext);
  if (!ctx) throw new Error("useStudio must be used inside <StudioProvider>");
  return ctx;
}
