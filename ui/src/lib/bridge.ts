// Talks to the Windows host through WebView2's message channel. In a normal browser it falls back to
// MockHost, so the same UI can be previewed with simulated sounds.
import { MockHost } from "./mock";
import type { HostMessage, UiMessage } from "./types";

type Listener = (msg: HostMessage) => void;

interface WebViewMessageEvent {
  data: unknown;
}
interface WebViewApi {
  postMessage(message: unknown): void;
  addEventListener(type: "message", listener: (e: WebViewMessageEvent) => void): void;
  removeEventListener(type: "message", listener: (e: WebViewMessageEvent) => void): void;
}

declare global {
  interface Window {
    chrome?: { webview?: WebViewApi };
  }
}

const webview: WebViewApi | undefined = typeof window !== "undefined" ? window.chrome?.webview : undefined;

/** True inside the Sound Board window; false in the browser preview. */
export const isHost = !!webview;

let mock: MockHost | null = null;
function getMock() {
  return (mock ??= new MockHost());
}

export const bridge = {
  send(msg: UiMessage) {
    if (webview) webview.postMessage(msg);
    else getMock().receive(msg);
  },
  subscribe(fn: Listener): () => void {
    if (webview) {
      const handler = (e: WebViewMessageEvent) => {
        const data = e.data as HostMessage | null;
        if (data && typeof data === "object" && "type" in data) fn(data);
      };
      webview.addEventListener("message", handler);
      return () => webview.removeEventListener("message", handler);
    }
    return getMock().subscribe(fn);
  },
  /** The simulated host, or null inside the real window. */
  mock(): MockHost | null {
    return webview ? null : getMock();
  },
};
