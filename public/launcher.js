import { renderTile, renderTiles } from "./dock.js";
import { tileKey, moveTile } from "./tiles.js";
import { SCENES } from "./scenes.js";

export function normalizeLayout(value = {}) {
  // Upgrade earlier row/column preferences to one of the three supported grids.
  const oldCapacity = Number(value?.columns) * Number(value?.rows);
  const perPage = [4, 6, 8].includes(Number(value?.perPage)) ? Number(value.perPage)
    : value?.perPage === undefined && [4, 6, 8].includes(oldCapacity) ? oldCapacity : 4;
  return {
    perPage,
    columns: perPage / 2,
    rows: 2,
    iconSize: { 4: 160, 6: 138, 8: 116 }[perPage],
    immersive: value?.immersive !== false,
    showLabels: value?.showLabels === true,
    background: SCENES.includes(value?.background) ? value.background : "aurora",
    theme: ["glass", "frost", "smoke"].includes(value?.theme) ? value.theme : "glass",
  };
}

export function pageCount(tiles, layout) {
  return Math.max(1, Math.ceil(tiles.length / (layout.columns * layout.rows)));
}

export function renderPages(state, layout, editing = false) {
  if (!state.tiles.length) return renderTiles(state);
  const capacity = layout.columns * layout.rows;
  return Array.from({ length: pageCount(state.tiles, layout) }, (_, page) =>
    `<div class="dock-page" role="group" aria-label="Page ${page + 1}">${state.tiles.slice(page * capacity, (page + 1) * capacity).map((tile) => renderTile(tile, { editing, launcher: true })).join("")}</div>`
  ).join("");
}

export function moveToTile(tiles, key, targetKey) {
  const from = tiles.findIndex((tile) => tileKey(tile) === key);
  const to = tiles.findIndex((tile) => tileKey(tile) === targetKey);
  return from < 0 || to < 0 ? tiles : moveTile(tiles, key, to - from);
}

/**
 * Tap on an app tile: bring a running app forward, or open it.
 * The phone's list of running apps can be out of date. A 404 means the app was
 * closed on the PC in the meantime, so the tap opens it again.
 */
export async function openApp(id, running, api) {
  const post = (path, body) => api(path, { method: "POST", body: JSON.stringify(body) });
  if (running) {
    try {
      await post("/api/apps/focus", { pid: running.pid, id: running.id });
      return "focused";
    } catch (error) {
      if (error.status !== 404) throw error;
    }
  }
  await post("/api/apps/launch", { id });
  return "opened";
}
