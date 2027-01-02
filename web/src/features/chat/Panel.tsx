import { useEffect, useRef, type ReactNode } from 'react';
import { useTranslations } from 'use-intl';
import { PRODUCT_NAME } from '../../shared/brand';
import { Icon } from '../../shared/ui/Icon';
import { useFitsPanel } from '../../shared/ui/useIsWide';
import styles from './Panel.module.css';

/** A sheet beside the conversation from 1,200 px, below that a page in its place, with its own way back. */
export function Panel({
  title,
  onClose,
  children,
}: {
  title: string;
  onClose: () => void;
  children: ReactNode;
}) {
  const t = useTranslations('panel');
  const isBeside = useFitsPanel();
  const place = useRef<HTMLElement>(null);
  const heading = useRef<HTMLHeadingElement>(null);

  useEffect(() => {
    const opener = document.activeElement;
    const panel = place.current;
    if (navigator.userActivation.hasBeenActive) heading.current?.focus();
    return () => {
      const focused = document.activeElement;
      if (focused !== document.body && panel?.contains(focused) === false) return;
      // What opened it may be hidden below it until the page has been drawn again.
      requestAnimationFrame(() => {
        if (opener instanceof HTMLElement && document.activeElement === document.body)
          opener.focus();
      });
    };
  }, []);

  useEffect(() => {
    if (isBeside) return;
    const before = document.title;
    document.title = `${title} · ${PRODUCT_NAME}`;
    return () => {
      document.title = before;
    };
  }, [isBeside, title]);

  const Title = isBeside ? 'h2' : 'h1';
  const close = (
    <button
      type="button"
      className={styles.close}
      aria-label={isBeside ? t('close') : t('back')}
      title={isBeside ? t('close') : t('back')}
      onClick={onClose}
    >
      <Icon name={isBeside ? 'close' : 'back'} />
    </button>
  );
  return (
    // Only Escape, which closes one layer; everything in it is operated by its own controls.
    // eslint-disable-next-line jsx-a11y-x/no-noninteractive-element-interactions -- See above.
    <section
      ref={place}
      className={styles.panel}
      aria-label={title}
      onKeyDown={({ key }) => {
        if (key === 'Escape') onClose();
      }}
    >
      <div className={styles.content}>
        <header className={styles.header}>
          {!isBeside && close}
          <Title ref={heading} tabIndex={-1}>
            {title}
          </Title>
          {isBeside && close}
        </header>
        {children}
      </div>
    </section>
  );
}
