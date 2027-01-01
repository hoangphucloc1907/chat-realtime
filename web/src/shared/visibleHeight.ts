/**
 * The keyboard of iOS lies over the page instead of making it lower, so the composer would be hidden below it or the name
 * of the conversation pushed out at the top. While it is open the app is as high as what can be seen (ChatPage.module.css).
 * Elsewhere `interactive-widget` in index.html does this, and the two heights are the same. Somebody who has zoomed in
 * sees less for another reason.
 */
export function followVisibleHeight() {
  const visible = window.visualViewport;
  if (visible === null) return () => undefined;
  const { style } = document.documentElement;
  const follow = () => {
    const isCovered = visible.scale === 1 && window.innerHeight - visible.height > 1;
    if (!isCovered) {
      style.removeProperty('--visible-height');
      return;
    }
    style.setProperty('--visible-height', `${String(visible.height)}px`);
    // Safari has moved the page up to show the input. It fits now.
    window.scrollTo(0, 0);
  };
  follow();
  visible.addEventListener('resize', follow);
  return () => {
    visible.removeEventListener('resize', follow);
    style.removeProperty('--visible-height');
  };
}
