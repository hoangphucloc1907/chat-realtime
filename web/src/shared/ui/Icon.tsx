import styles from './Icon.module.css';

/** Outlines of 1.6 px in a field of 20 (design.md §5). */
const paths = {
  clip: 'M17 9.2l-7.4 7.4a4.6 4.6 0 01-6.5-6.5l7.4-7.4a3.05 3.05 0 014.3 4.3l-7.4 7.4a1.5 1.5 0 01-2.1-2.1l6.8-6.8',
  close: 'M5 5l10 10M15 5L5 15',
  download: 'M10 3v10M6 9.5l4 4 4-4M4 16.5h12',
  file: 'M5 2.5h6.5L15.5 6.5V17.5H5zM11.5 2.5v4h4',
  picture:
    'M5 4h10a2 2 0 012 2v8a2 2 0 01-2 2H5a2 2 0 01-2-2V6a2 2 0 012-2zM3.5 14l4-4 3 3 2-2 4 4',
  play: 'M6.5 4v12l9-6z',
  pause: 'M7 4.5v11M13 4.5v11',
  upload: 'M10 13V3M6 6.5l4-4 4 4M4 16.5h12',
  warning: 'M10 2.8a7.2 7.2 0 100 14.4 7.2 7.2 0 000-14.4zM10 6v5M10 13.8v.1',
  zoom: 'M8.8 3a5.8 5.8 0 100 11.6A5.8 5.8 0 008.8 3zM13 13l4 4M8.8 6.3v5M6.3 8.8h5',
};
export type IconName = keyof typeof paths;

/** Says nothing to a screen reader: whoever uses it also has words. */
export function Icon({ name, isSmall = false }: { name: IconName; isSmall?: boolean }) {
  return (
    <svg
      className={styles.icon}
      data-small={isSmall || undefined}
      viewBox="0 0 20 20"
      aria-hidden="true"
    >
      <path d={paths[name]} />
    </svg>
  );
}
