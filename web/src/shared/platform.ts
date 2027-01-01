// What the device is, where the steps for notifications differ. Nothing else may depend on it.

const isTouch = () => navigator.maxTouchPoints > 1;

/** An iPad says that it is a Mac; no Mac has a touch screen. */
const isApplePhoneOrTablet = () =>
  /iPhone|iPad|iPod/.test(navigator.userAgent) ||
  (navigator.userAgent.includes('Macintosh') && isTouch());

/** Opened from the home screen or as a window of its own, without the bar of a browser. */
export const isInstalled = () =>
  window.matchMedia('(display-mode: standalone)').matches ||
  (navigator as { standalone?: boolean }).standalone === true;

/** iOS has notifications only for apps on the home screen. */
export const mustBeInstalled = () => isApplePhoneOrTablet() && !isInstalled();

/** Chrome asks in a corner that can be overlooked, and sometimes only with a bell beside the address. */
export const isPhone = () => isTouch() && /Mobi|Android|iPhone|iPad/.test(navigator.userAgent);
