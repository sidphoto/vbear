import type { JobView } from "../contracts";
import { DesignWorkbench } from "./DesignWorkbench";
import { EditorWorkbench } from "./EditorWorkbench";
import { PublishWorkbench } from "./PublishWorkbench";
import { SupportWorkbench } from "./SupportWorkbench";

interface Props {
  /** The bear whose workbench is open. */
  bearId: string;
  bearName: string;
  jobs: JobView[];
  nameOf: (bearId: string) => string;
  acceptJob: (job: JobView) => void;
  onPickFile: (file: File) => void;
  feedMessage: { tone: "info" | "error"; text: string } | null;
  onDelivered: (toBearId: string) => void;
  onClose: () => void;
}

/** Picks the workbench that belongs to the bear. A bear with none shows nothing. */
export function WorkbenchHost({ bearId, bearName, jobs, nameOf, acceptJob, onPickFile, feedMessage, onDelivered, onClose }: Props) {
  switch (bearId) {
    case "editor-bear":
      return <EditorWorkbench bearId={bearId} bearName={bearName} jobs={jobs} onPickFile={onPickFile} feedMessage={feedMessage} nameOf={nameOf} onDelivered={onDelivered} onClose={onClose} />;
    case "design-bear":
      return <DesignWorkbench bearId={bearId} bearName={bearName} jobs={jobs} nameOf={nameOf} acceptJob={acceptJob} onDelivered={onDelivered} onClose={onClose} />;
    case "publish-bear":
      return <PublishWorkbench bearId={bearId} bearName={bearName} jobs={jobs} nameOf={nameOf} acceptJob={acceptJob} onDelivered={onDelivered} onClose={onClose} />;
    case "support-bear":
      return <SupportWorkbench bearId={bearId} bearName={bearName} jobs={jobs} nameOf={nameOf} onDelivered={onDelivered} onClose={onClose} />;
    default:
      return null;
  }
}
