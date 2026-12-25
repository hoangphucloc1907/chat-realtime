import { useEffect, useRef } from 'react';
import { PRODUCT_NAME } from '../brand';
import styles from './ScreenTitle.module.css';

/**
 * The heading of a screen, also in the title of the tab. When a screen replaces another one it takes the focus, so that
 * keyboard and screen reader continue there; not when the page has just been opened.
 */
export function ScreenTitle({ children }: { children: string }) {
  const heading = useRef<HTMLHeadingElement>(null);

  useEffect(() => {
    if (navigator.userActivation.hasBeenActive) heading.current?.focus();
  }, []);

  useEffect(() => {
    document.title = `${children} · ${PRODUCT_NAME}`;
  }, [children]);

  return (
    <h1 ref={heading} tabIndex={-1} className={styles.title}>
      {children}
    </h1>
  );
}
