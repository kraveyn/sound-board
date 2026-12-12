import { createRoot } from "react-dom/client";
import App from "./App";
import { PreviewStage } from "./components/PreviewStage";
import { isHost } from "./lib/bridge";
import "./index.css";

document.documentElement.dataset.host = isHost ? "webview2" : "preview";

createRoot(document.getElementById("root") as HTMLElement).render(
  isHost ? (
    <App />
  ) : (
    <PreviewStage>
      <App />
    </PreviewStage>
  ),
);
