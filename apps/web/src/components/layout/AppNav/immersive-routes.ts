/**
 * Immersive routes where the global navbar chrome is replaced by an in-session
 * layout. Shared by {@link MobileBottomBar} (to hide itself) and `DesktopShell`
 * (to drop the bottom-bar padding) so the two stay in sync.
 */
const IMMERSIVE_ROUTE_PATTERNS = [
  /^\/sessions\/[^/]+\/live(\/|$)/,
  /^\/library\/[^/]+\/play(\/|$)/,
  // #3146 Slice 2: the GameNight live hub renders its own mobile tab-nav
  // (NightLiveHub MobileBody), so it hides the global bottom bar to avoid a
  // double bottom-nav — like the session live view above.
  /^\/game-nights\/[^/]+\/live(\/|$)/,
];

export function isImmersiveRoute(pathname: string): boolean {
  return IMMERSIVE_ROUTE_PATTERNS.some(pattern => pattern.test(pathname));
}

/**
 * #5406: the routes whose page fills the window under the bars of the app, without the document scrolling: the chat
 * of a game, where the conversation scrolls inside and the question field stays in view. `DesktopShell` gives them a
 * root as tall as the window and a `main` that is a flex column, and the page takes what is left (`flex-1`): the
 * geometry is the flex's, so the banners above `main` and the bars on the phone and the desktop count by themselves.
 * The page used to subtract the bars itself (`calc(100dvh - 8rem)`), and every banner pushed the field off the window.
 *
 * `/chat/[threadId]` is an old address that shows the shape of the chat while it reads the thread, then goes there.
 * Unlike the immersive routes, the bars of the app stay.
 */
const FILLS_VIEWPORT_ROUTE_PATTERNS = [
  /^\/library\/(?:private\/)?[^/]+\/agent\/?$/,
  /^\/chat\/(?!new\/?$)[^/]+\/?$/,
];

export function fillsViewport(pathname: string): boolean {
  return FILLS_VIEWPORT_ROUTE_PATTERNS.some(pattern => pattern.test(pathname));
}
