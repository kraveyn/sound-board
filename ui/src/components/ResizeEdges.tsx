import { bridge, isHost } from "@/lib/bridge";

/** Thin grab strips on the top and bottom edges; the window is resized by Windows itself. */
export function ResizeEdges() {
  if (!isHost) return null;
  const start = (edge: string) => (e: React.MouseEvent) => {
    if (e.button !== 0) return;
    e.preventDefault();
    bridge.send({ type: "resize", edge });
  };
  return (
    <>
      <div className="fixed inset-x-4 top-0 z-50 h-[4px] cursor-ns-resize" onMouseDown={start("top")} />
      <div className="fixed inset-x-4 bottom-0 z-50 h-[5px] cursor-ns-resize" onMouseDown={start("bottom")} />
    </>
  );
}
