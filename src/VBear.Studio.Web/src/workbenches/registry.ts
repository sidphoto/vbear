// Which bears have a workbench, and what each one is called. Plain data, so the canvas and the tests share it.

export const WORKBENCH_BEARS = ["editor-bear", "design-bear", "publish-bear", "support-bear"] as const;

const TITLES: Record<string, string> = {
  "editor-bear": "剪輯工作台",
  "design-bear": "圖文工作台",
  "publish-bear": "發布工作台",
  "support-bear": "客服工作台",
};

export const hasWorkbench = (bearId: string): boolean => bearId in TITLES;

/** 「剪輯工作台」 etc., or null for a bear with no workbench. */
export const workbenchTitle = (bearId: string): string | null => TITLES[bearId] ?? null;
