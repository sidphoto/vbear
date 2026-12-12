import { useEffect, useRef, type ReactNode } from "react";

interface Props {
  /** The heading and the dialog's accessible name, for example 「圖文熊的圖文工作台」. */
  title: string;
  onClose: () => void;
  children: ReactNode;
}

/** The modal every workbench sits in: the dark backdrop, a heading, a close button, Escape to close, focus on the close button. */
export function WorkbenchFrame({ title, onClose, children }: Props) {
  const closeRef = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    closeRef.current?.focus();
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") onClose();
    };
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, [onClose]);

  return (
    <div className="modal-backdrop" onClick={onClose} data-testid="workbench-backdrop">
      <div className="modal workbench" role="dialog" aria-modal="true" aria-label={title} onClick={(e) => e.stopPropagation()} data-testid="workbench">
        <header className="modal-head">
          <h2>{title}</h2>
          <button type="button" ref={closeRef} className="modal-close" onClick={onClose} aria-label="關閉工作台" data-testid="workbench-close">
            ✕
          </button>
        </header>
        {children}
      </div>
    </div>
  );
}
