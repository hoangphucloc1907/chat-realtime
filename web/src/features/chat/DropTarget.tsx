import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useTranslations } from 'use-intl';
import { Icon } from '../../shared/ui/Icon';
import styles from './DropTarget.module.css';

const hasFiles = ({ dataTransfer }: { dataTransfer: DataTransfer | null }) =>
  dataTransfer?.types.includes('Files') === true;

/**
 * Files can be dropped everywhere on the conversation. The button beside the input does the same for everybody who does not
 * drag (WCAG 2.5.7). `onFiles` is null where nobody can write.
 */
export function DropTarget({
  name,
  className,
  onFiles,
  children,
}: {
  name: string;
  className: string | undefined;
  onFiles: ((files: File[]) => void) | null;
  children: ReactNode;
}) {
  const t = useTranslations('files');
  const [isOver, setOver] = useState(false);
  const place = useRef<HTMLDivElement>(null);

  // Beside it the browser would open the file in place of this page.
  useEffect(() => {
    const ignore = (event: DragEvent) => {
      if (!hasFiles(event) || event.defaultPrevented) return;
      event.preventDefault();
      if (event.dataTransfer) event.dataTransfer.dropEffect = 'none';
    };
    addEventListener('dragover', ignore);
    addEventListener('drop', ignore);
    return () => {
      removeEventListener('dragover', ignore);
      removeEventListener('drop', ignore);
    };
  }, []);

  return (
    <div
      ref={place}
      className={className}
      onDragEnter={(event) => {
        if (onFiles !== null && hasFiles(event)) setOver(true);
      }}
      onDragOver={(event) => {
        if (onFiles === null || !hasFiles(event)) return;
        event.preventDefault();
        event.dataTransfer.dropEffect = 'copy';
      }}
      onDragLeave={({ relatedTarget }) => {
        // Also fires on the way from one element inside to another.
        const isInside = relatedTarget instanceof Node && place.current?.contains(relatedTarget);
        if (isInside !== true) setOver(false);
      }}
      onDrop={(event) => {
        setOver(false);
        if (onFiles === null || !hasFiles(event)) return;
        event.preventDefault();
        onFiles([...event.dataTransfer.files]);
      }}
    >
      {children}
      {isOver && (
        <div className={styles.drop}>
          <Icon name="upload" />
          <p className={styles.title}>{t('drop', { name })}</p>
          <p className={styles.hint}>{t('allowed')}</p>
        </div>
      )}
    </div>
  );
}
