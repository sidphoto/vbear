import { useRef, useState } from "react";
import { UPLOAD_BEHAVIORS, type AnchorBehavior, type StudioLayout } from "./../contracts";
import { checkUploadFile, uploadCustomObject } from "./api";

interface Props {
  onLayout: (layout: StudioLayout) => void;
}

/** Edit-mode panel: choose a PNG or WebP picture, say what it does, and it appears in the office. */
export function UploadPanel({ onLayout }: Props) {
  const fileRef = useRef<HTMLInputElement>(null);
  const [name, setName] = useState("");
  const [behavior, setBehavior] = useState<AnchorBehavior>("coffee");
  const [width, setWidth] = useState(2);
  const [height, setHeight] = useState(2);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ tone: "error" | "ok"; text: string } | null>(null);

  async function submit() {
    const file = fileRef.current?.files?.[0];
    if (!file) {
      setMessage({ tone: "error", text: "請先選一張 PNG 或 WebP 圖片。" });
      return;
    }
    const problem = checkUploadFile(file);
    if (problem) {
      setMessage({ tone: "error", text: problem });
      return;
    }
    setBusy(true);
    setMessage(null);
    const result = await uploadCustomObject({ file, name: name.trim(), behavior, widthCells: width, heightCells: height });
    setBusy(false);
    if (result.ok) {
      onLayout(result.layout);
      setMessage({ tone: "ok", text: "已放進辦公室，可以直接拖曳到想要的位置。" });
      setName("");
      if (fileRef.current) fileRef.current.value = "";
    } else {
      setMessage({ tone: "error", text: result.message });
    }
  }

  const sizes = [1, 2, 3, 4, 5, 6, 7, 8];
  return (
    <form
      className="upload-panel"
      data-testid="upload-panel"
      onSubmit={(e) => {
        e.preventDefault();
        void submit();
      }}
    >
      <strong>新增自訂物件</strong>
      <input ref={fileRef} type="file" accept=".png,.webp,image/png,image/webp" aria-label="圖片檔（PNG 或 WebP，10 MB 以內）" data-testid="upload-file" />
      <input
        type="text"
        value={name}
        maxLength={24}
        placeholder="名稱（可不填）"
        aria-label="物件名稱"
        onChange={(e) => setName(e.target.value)}
        data-testid="upload-name"
      />
      <select value={behavior} onChange={(e) => setBehavior(e.target.value as AnchorBehavior)} aria-label="小熊遇到它會做什麼" data-testid="upload-behavior">
        {UPLOAD_BEHAVIORS.map((b) => (
          <option key={b.value} value={b.value}>
            {b.label}
          </option>
        ))}
      </select>
      <label>
        寬
        <select value={width} onChange={(e) => setWidth(Number(e.target.value))} data-testid="upload-width">
          {sizes.map((n) => (
            <option key={n} value={n}>{n} 格</option>
          ))}
        </select>
      </label>
      <label>
        高
        <select value={height} onChange={(e) => setHeight(Number(e.target.value))} data-testid="upload-height">
          {sizes.map((n) => (
            <option key={n} value={n}>{n} 格</option>
          ))}
        </select>
      </label>
      <button type="submit" disabled={busy} data-testid="upload-submit">
        {busy ? "上傳中…" : "上傳"}
      </button>
      {message && (
        <span className={`upload-message ${message.tone}`} role={message.tone === "error" ? "alert" : "status"} data-testid="upload-message">
          {message.text}
        </span>
      )}
    </form>
  );
}
