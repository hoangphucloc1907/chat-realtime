/**
 * The keyboard of iOS lies over the page instead of making it lower, so the composer would be hidden below it or the name
 * of the conversation pushed out at the top. While it is open the app is as high as what can be seen, and where that is:
 * Safari moves the visible part over the page to show an input (ChatPage.module.css). Elsewhere `interactive-widget` in
 * index.html does this, and the two heights are the same. Somebody who has zoomed in sees less for another reason.
 */
export function followVisibleHeight() {
  const visible = window.visualViewport;
  if (visible === null) return () => undefined;
  const { style } = document.documentElement;
  let height = 0;
  const follow = () => {
    const isCovered = visible.scale === 1 && window.innerHeight - visible.height > 1;
    if (!isCovered) {
      height = 0;
      style.removeProperty('--visible-height');
      style.removeProperty('--visible-top');
      return;
    }
    style.setProperty('--visible-height', `${String(visible.height)}px`);
    style.setProperty('--visible-top', `${String(visible.offsetTop)}px`);
    if (height === visible.height) return;
    height = visible.height;
    // A page that scrolls has become lower, and the field with the focus may be below its end now.
    document.activeElement?.scrollIntoView({ block: 'nearest' });
  };
  follow();
  visible.addEventListener('resize', follow);
  visible.addEventListener('scroll', follow);
  return () => {
    visible.removeEventListener('resize', follow);
    visible.removeEventListener('scroll', follow);
    style.removeProperty('--visible-height');
    style.removeProperty('--visible-top');
  };
}
