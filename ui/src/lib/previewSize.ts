// The browser preview's widget. Windows' Text size setting (Settings > Accessibility > Text size) zooms the real
// window's page as a whole: at 120% the 352 px window holds a 293 px page. ?textscale=120 shows the preview the same way.
export const PREVIEW_TEXT_SCALE = (() => {
  const v = Number(new URLSearchParams(window.location.search).get("textscale"));
  return v >= 100 && v <= 225 ? v / 100 : 1;
})();
export const PREVIEW_WIDTH = 352 / PREVIEW_TEXT_SCALE;
export const PREVIEW_HEIGHT = 560 / PREVIEW_TEXT_SCALE;
