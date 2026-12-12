import { useEffect, useMemo, useRef, useState, type DragEvent as ReactDragEvent, type KeyboardEvent as ReactKeyboardEvent, type PointerEvent as ReactPointerEvent } from "react";
import { assetUrl, type JobView, type StudioLayout, type StudioObject } from "./../contracts";
import { moveObject } from "./api";
import { EditkinLamp } from "./EditkinLamp";
import { dragHasFiles, EDITOR_BEAR_ID, jobLabel, latestJob } from "./jobs";
import { BEAR_CELLS, blockedBy, bubbleFor, deskHandoffLine, deskLabelEdge, deskTest, dragTarget, fitsInGrid, idlePoseFor, placeBear } from "./placement";
import type { BearView } from "./state";
import { hasWorkbench, workbenchTitle } from "../workbenches/registry";

interface Props {
  layout: StudioLayout;
  bears: BearView[];
  editMode: boolean;
  onLayout: (layout: StudioLayout) => void;
  onError: (message: string | null) => void;
  /** Jobs of every bear; a desk summarises the newest job its bear holds. */
  jobs: JobView[];
  /** A video was dropped on the editor bear's desk. */
  onFeed: (file: File) => void;
  /** A bear that has a workbench was clicked (or activated with Enter or Space). */
  onOpenWorkbench: (bearId: string) => void;
}

interface Drag {
  id: string;
  startX: number;
  startY: number;
  dx: number;
  dy: number;
  /** Cell size in screen pixels when the drag began. */
  cellPx: number;
}

const pct = (n: number, of: number) => `${(n / of) * 100}%`;

const isWalking = (b: BearView) => (b.state === "walkingToAnchor" || b.state === "walkingHandoff") && !!b.path;

/** The current time, refreshed every animation frame while `active` (the browser pauses frames when the page is hidden). */
function useFrameClock(active: boolean): number {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (!active) return;
    let id = 0;
    const tick = () => {
      setNow(Date.now());
      id = requestAnimationFrame(tick);
    };
    id = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(id);
  }, [active]);
  return now;
}

/**
 * The office floor: a columns×rows grid drawn with percentages, so it scales with the window and keeps its proportions.
 * In edit mode objects can be dragged onto another cell; the server has the last word and a refusal puts the object back.
 */
export function OfficeCanvas({ layout, bears, editMode, onLayout, onError, jobs, onFeed, onOpenWorkbench }: Props) {
  const floorRef = useRef<HTMLDivElement>(null);
  const [drag, setDragState] = useState<Drag | null>(null);
  // The ref is what the pointer handlers read, so a release always sees the latest move even before React re-renders.
  const dragRef = useRef<Drag | null>(null);
  const setDrag = (d: Drag | null) => {
    dragRef.current = d;
    setDragState(d);
  };
  /** Position shown while a PUT is in flight, so the object does not jump back before the server answers. */
  const [pending, setPending] = useState<Record<string, { gridX: number; gridY: number }>>({});

  const nameOf = useMemo(() => {
    const names = new Map<string, string>();
    for (const o of layout.objects) names.set(o.id, o.name);
    for (const b of bears) names.set(b.id, b.name);
    // A handoff walks to the receiver's desk: the bubble names the bear sitting there, not the furniture.
    for (const o of layout.objects) {
      if (o.kind === "workstation" && o.assignedBotId) {
        const owner = bears.find((b) => b.id === o.assignedBotId);
        if (owner) names.set(o.id, owner.name);
      }
    }
    return (id: string) => names.get(id);
  }, [layout, bears]);
  const isDesk = useMemo(() => deskTest(layout), [layout]);

  const objects = useMemo(
    () => [...layout.objects].sort((a, b) => a.zIndex - b.zIndex || a.gridY - b.gridY),
    [layout.objects],
  );

  const dragged = drag ? layout.objects.find((o) => o.id === drag.id) : undefined;
  const dropCell =
    drag && dragged ? dragTarget(dragged, drag.dx, drag.dy, drag.cellPx) : null;
  const blocker = dropCell && dragged ? blockedBy(layout, dragged, dropCell.gridX, dropCell.gridY) : undefined;
  const dropOk = dropCell && dragged ? fitsInGrid(dropCell.gridX, dropCell.gridY, dragged, layout) && !blocker : false;
  const clock = useFrameClock(bears.some(isWalking));
  /** True while a file is held over the editor bear's desk. */
  const [dropActive, setDropActive] = useState(false);

  /** Only the editor bear's desk and the bear itself take files; everything else lets the page ignore the drop. */
  const dropProps = (accepts: boolean) =>
    accepts && !editMode
      ? {
          onDragEnter: (e: ReactDragEvent) => {
            if (!dragHasFiles(e.dataTransfer?.types)) return;
            e.preventDefault();
            setDropActive(true);
          },
          onDragOver: (e: ReactDragEvent) => {
            if (!dragHasFiles(e.dataTransfer?.types)) return;
            e.preventDefault();
            e.dataTransfer.dropEffect = "copy";
            setDropActive(true);
          },
          onDragLeave: (e: ReactDragEvent) => {
            // Moving between the desk and the bear fires a leave for the one we left; only clear when truly outside.
            if (!e.currentTarget.contains(e.relatedTarget as Node | null)) setDropActive(false);
          },
          onDrop: (e: ReactDragEvent) => {
            if (!dragHasFiles(e.dataTransfer?.types)) return;
            e.preventDefault();
            setDropActive(false);
            const file = e.dataTransfer.files?.[0];
            if (file) onFeed(file);
          },
        }
      : {};

  const openOnKey = (e: ReactKeyboardEvent, bearId: string) => {
    if (e.key === "Enter" || e.key === " ") {
      e.preventDefault();
      onOpenWorkbench(bearId);
    }
  };

  function onPointerDown(e: ReactPointerEvent<HTMLDivElement>, obj: StudioObject) {
    if (!editMode || e.button !== 0 || pending[obj.id]) return;
    const rect = floorRef.current?.getBoundingClientRect();
    if (!rect || rect.width === 0) return;
    try {
      e.currentTarget.setPointerCapture(e.pointerId);
    } catch {
      /* capture is a nicety (keeps tracking outside the box); the drag still works without it */
    }
    onError(null);
    setDrag({ id: obj.id, startX: e.clientX, startY: e.clientY, dx: 0, dy: 0, cellPx: rect.width / layout.columns });
  }

  function onPointerMove(e: ReactPointerEvent<HTMLDivElement>) {
    const d = dragRef.current;
    if (!d) return;
    setDrag({ ...d, dx: e.clientX - d.startX, dy: e.clientY - d.startY });
  }

  async function finish(e: ReactPointerEvent<HTMLDivElement>, cancelled: boolean) {
    const d = dragRef.current;
    const dragged = d ? layout.objects.find((o) => o.id === d.id) : undefined;
    if (!d || !dragged) return;
    if (e.currentTarget.hasPointerCapture(e.pointerId)) e.currentTarget.releasePointerCapture(e.pointerId);
    // Drop where the preview box was last shown (the last pointer move), not at the release event's own position.
    const target = dragTarget(dragged, d.dx, d.dy, d.cellPx);
    setDrag(null);
    if (cancelled || (target.gridX === dragged.gridX && target.gridY === dragged.gridY)) return;
    if (!fitsInGrid(target.gridX, target.gridY, dragged, layout)) {
      onError(`「${dragged.name}」放不進辦公室（目標格 ${target.gridX},${target.gridY} 超出 ${layout.columns}×${layout.rows} 格），已退回原位。`);
      return;
    }
    const blocking = blockedBy(layout, dragged, target.gridX, target.gridY);
    if (blocking) {
      onError(`「${dragged.name}」不能壓在「${blocking.name}」上（工位和互動點不能重疊），已退回原位。`);
      return;
    }
    const id = dragged.id;
    setPending((p) => ({ ...p, [id]: target }));
    const result = await moveObject(id, target.gridX, target.gridY);
    setPending((p) => {
      const { [id]: _gone, ...rest } = p;
      return rest;
    });
    if (result.ok) onLayout(result.layout);
    else onError(result.message);
  }

  return (
    <div className={`floor-frame${editMode ? " editing" : ""}`}>
      <div
        ref={floorRef}
        className="floor"
        style={{ aspectRatio: `${layout.columns} / ${layout.rows}` }}
        data-testid="office-floor"
        data-columns={layout.columns}
        data-rows={layout.rows}
      >
        {editMode && (
          <div
            className="grid-lines"
            style={{ backgroundSize: `${100 / layout.columns}% ${100 / layout.rows}%` }}
            aria-hidden="true"
          />
        )}

        {editMode && drag && dragged && dropCell && (
          <div
            className={`drop-ghost${dropOk ? "" : " bad"}`}
            style={{
              left: pct(dropCell.gridX, layout.columns),
              top: pct(dropCell.gridY, layout.rows),
              width: pct(dragged.widthCells, layout.columns),
              height: pct(dragged.heightCells, layout.rows),
            }}
            aria-hidden="true"
          />
        )}

        {objects.map((o) => {
          const at = pending[o.id] ?? o;
          const isDragging = drag?.id === o.id;
          const cellW = drag ? drag.cellPx : 0;
          const isEditorDesk = o.kind === "workstation" && o.assignedBotId === EDITOR_BEAR_ID;
          // Every bear's desk says what its newest job is doing (a job moves from desk to desk).
          const deskJob = o.kind === "workstation" && o.assignedBotId && !editMode ? latestJob(jobs, o.assignedBotId) : null;
          const jobLine = deskJob ? jobLabel(deskJob) : null;
          const handingOver = editMode ? null : deskHandoffLine(layout, o, bears);
          const deskEdge = deskLabelEdge(layout, at, o);
          return (
            <div
              key={o.id}
              className={`object kind-${o.kind}${isDragging ? " dragging" : ""}${pending[o.id] ? " saving" : ""}${isEditorDesk && dropActive ? " drop-active" : ""}`}
              style={{
                left: pct(at.gridX, layout.columns),
                top: pct(at.gridY, layout.rows),
                width: pct(o.widthCells, layout.columns),
                height: pct(o.heightCells, layout.rows),
                zIndex: o.zIndex,
                transform: isDragging && drag ? `translate(${drag.dx}px, ${drag.dy}px)` : undefined,
                touchAction: editMode ? "none" : undefined,
              }}
              data-testid={`object-${o.id}`}
              data-grid-x={at.gridX}
              data-grid-y={at.gridY}
              data-cell-px={cellW || undefined}
              onPointerDown={(e) => onPointerDown(e, o)}
              onPointerMove={onPointerMove}
              onPointerUp={(e) => void finish(e, false)}
              onPointerCancel={(e) => void finish(e, true)}
              title={editMode ? `拖曳「${o.name}」到新位置` : isEditorDesk ? `${o.name}：把 .mp4 或 .mov 拖到這裡` : o.name}
              {...dropProps(isEditorDesk)}
            >
              <img src={assetUrl(o.assetId)} alt={o.name} draggable={false} />
              {editMode && <span className="object-tag">{o.name}</span>}
              {isEditorDesk && !editMode && <EditkinLamp />}
              {isEditorDesk && !editMode && dropActive && <div className="drop-hint" data-testid="drop-hint">放開就交給剪輯熊</div>}
              {handingOver && (
                <div className="desk-handoff" data-testid="desk-handoff" data-bear={o.assignedBotId ?? undefined}>
                  {handingOver}
                </div>
              )}
              {!handingOver && jobLine && deskJob && (
                <div className={`desk-job tone-${jobLine.tone}${deskEdge ? ` edge-${deskEdge}` : ""}`} data-testid="desk-job" data-bear={deskJob.bearId} data-status={deskJob.status} title={deskJob.originalName}>
                  {jobLine.label} · {deskJob.originalName}
                </div>
              )}
            </div>
          );
        })}

        {bears.map((b) => {
          const sinceMs = Date.parse(b.stateSince);
          const place = placeBear(layout, b, { nowMs: clock, sinceMs: Number.isNaN(sinceMs) ? clock : sinceMs });
          if (!place) return null;
          const bubble = bubbleFor(b, nameOf, isDesk, latestJob(jobs, b.id)?.status === "awaitingApproval");
          const opensWorkbench = hasWorkbench(b.id) && !editMode;
          const takesFiles = b.id === EDITOR_BEAR_ID && !editMode;
          const benchName = workbenchTitle(b.id);
          // B09～B11 are one drawing for every bear, so the name tag (in the bear's own colour) says whose it is.
          const idlePose = place.walking ? null : idlePoseFor(layout, b);
          return (
            <div
              key={b.id}
              className={`bear state-${b.state}${b.acknowledging ? " acknowledging" : ""}${place.sitting ? " sitting" : " standing"}${place.walking ? " walking" : ""}${idlePose ? " shared-pose" : ""}${opensWorkbench ? " clickable" : ""}`}
              style={{
                left: pct(place.x, layout.columns),
                top: pct(place.y, layout.rows),
                width: pct(BEAR_CELLS, layout.columns),
                height: pct(BEAR_CELLS, layout.rows),
              }}
              data-testid={`bear-${b.id}`}
              data-state={b.state}
              data-pose={place.sitting ? "sitting" : "standing"}
              data-walking={place.walking ? "true" : undefined}
              data-idle-pose={idlePose?.assetId}
              data-carrying={b.state === "walkingHandoff" ? "true" : undefined}
              {...(opensWorkbench
                ? {
                    role: "button",
                    tabIndex: 0,
                    "aria-label": `${b.name}：打開${benchName}`,
                    title: `${b.name}：點一下打開${benchName}`,
                    onClick: () => onOpenWorkbench(b.id),
                    onKeyDown: (e: ReactKeyboardEvent) => openOnKey(e, b.id),
                  }
                : {})}
              {...dropProps(takesFiles)}
            >
              {bubble && (
                <div className={`bubble bubble-${bubble.tone}`} data-testid={`bubble-${b.id}`}>
                  {bubble.text}
                </div>
              )}
              {b.state === "walkingHandoff" && (
                <span className="carry" data-testid={`carry-${b.id}`} role="img" aria-label="手上拿著文件袋">
                  📁
                </span>
              )}
              <img
                className="bear-img"
                src={assetUrl(idlePose ? idlePose.assetId : place.sitting ? b.sittingAssetId : b.standingAssetId)}
                alt={idlePose ? `${b.name}（${idlePose.label}）` : `${b.name}（${place.sitting ? "坐" : "站"}）`}
                draggable={false}
              />
              <div className="bear-name" data-testid={`bear-name-${b.id}`} style={{ background: b.vColor }}>
                {b.name}
              </div>
            </div>
          );
        })}
      </div>
    </div>
  );
}
