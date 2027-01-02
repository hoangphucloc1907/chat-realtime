import { useEffect, useId, type ReactNode } from 'react';
import { useTranslations } from 'use-intl';
import { push, usePush, type PushState } from '../../data/push';
import { useQuoting } from '../../data/quoting';
import { PRODUCT_NAME } from '../../shared/brand';
import { isInstalled, isPhone } from '../../shared/platform';
import { Checkbox } from '../../shared/ui/Checkbox';
import { Icon } from '../../shared/ui/Icon';
import { AppIcon } from '../../shared/ui/Logo';
import { useFitsPanel } from '../../shared/ui/useIsWide';
import styles from './NotificationSettings.module.css';

/** Notifications on this device, and what they say on all of them (FR-080, FR-082). */
export function NotificationSettings() {
  const state = usePush();

  useEffect(() => {
    // Somebody may have changed something in the settings of the browser meanwhile.
    const look = () => {
      if (document.visibilityState === 'visible') void push.check(true);
    };
    look();
    document.addEventListener('visibilitychange', look);
    return () => {
      document.removeEventListener('visibilitychange', look);
    };
  }, []);

  if (state.status === 'install') return <InstallFirst />;
  return (
    <>
      {state.status === 'unsupported' ? (
        <Unsupported />
      ) : state.status === 'blocked' ? (
        <Blocked />
      ) : (
        <ThisDevice state={state} />
      )}
      <AllDevices />
    </>
  );
}

function Part({ title, children }: { title: string; children: ReactNode }) {
  const id = useId();
  // No level is left out: below the title of the page, or of the panel beside the conversation.
  const Title = useFitsPanel() ? 'h3' : 'h2';
  return (
    <section aria-labelledby={id} className={styles.part}>
      <Title id={id} className={styles.title}>
        {title}
      </Title>
      {children}
    </section>
  );
}

function ThisDevice({ state: { status, busy, problem } }: { state: PushState }) {
  const t = useTranslations('push');
  const isKnown = status === 'on' || status === 'off' || status === 'lost';
  const isOn = busy === 'turningOn' || busy === 'asking' || (status === 'on' && busy === null);
  const news =
    busy === 'asking' ? (
      t('askingTitle')
    ) : busy === 'turningOn' ? (
      t('turningOn')
    ) : busy === 'turningOff' ? (
      t('turningOff')
    ) : problem !== null && isKnown ? null : status === 'lost' ? (
      t('lostSettings')
    ) : status === 'unknown' ? (
      t('reading')
    ) : status === 'failed' ? (
      <>
        {t('unknown')}{' '}
        <button type="button" className={styles.link} onClick={() => void push.check(true)}>
          {t('retry')}
        </button>
      </>
    ) : null;
  return (
    <Part title={t('thisDevice')}>
      <Checkbox
        label={t('notify')}
        hint={t('notifyHint', { app: PRODUCT_NAME })}
        checked={isKnown || busy !== null ? isOn : null}
        isBusy={busy !== null}
        news={news}
        error={
          problem !== null && isKnown && busy === null
            ? status === 'on'
              ? t('turnOffFailed')
              : t('turnOnFailed')
            : null
        }
        onChange={(isWanted) => {
          if (isWanted) push.turnOn('settings');
          else void push.turnOff();
        }}
      />
    </Part>
  );
}

function AllDevices() {
  const t = useTranslations('push');
  const { isQuoted, isBusy, hasFailed, choose, retry } = useQuoting();
  return (
    <Part title={t('allDevices')}>
      <Checkbox
        label={t('quote')}
        hint={t('quoteHint')}
        checked={isQuoted}
        isBusy={isBusy}
        news={
          isQuoted !== null ? null : hasFailed ? (
            <>
              {t('unknown')}{' '}
              <button type="button" className={styles.link} onClick={retry}>
                {t('retry')}
              </button>
            </>
          ) : (
            t('reading')
          )
        }
        error={isQuoted !== null && hasFailed ? t('notStored') : null}
        onChange={choose}
      />
      <Example isQuoted={isQuoted} />
    </Part>
  );
}

/** What the system draws, so it looks like a card on purpose. Only the words and the icon are ours. */
function Example({ isQuoted }: { isQuoted: boolean | null }) {
  const t = useTranslations('push');
  const name = t('exampleName');
  return (
    <div className={styles.example}>
      <p>{t('example')}</p>
      <div className={styles.system} data-unknown={isQuoted === null || undefined}>
        <AppIcon className={styles.app} />
        <div aria-live="polite" className={styles.words}>
          <strong>{isQuoted === false ? PRODUCT_NAME : name}</strong>
          <span>{isQuoted === false ? t('exampleHidden', { name }) : t('exampleText')}</span>
        </div>
        <span className={styles.time}>{t('now')}</span>
      </div>
    </div>
  );
}

const icon = (name: 'share' | 'dots' | 'addBox' | 'sliders') => () => (
  <span className={styles.sign}>
    <Icon name={name} />
  </span>
);

function Blocked() {
  const t = useTranslations('push');
  const isApp = isInstalled() && isPhone();
  return (
    <Part title={t('thisDevice')}>
      <p>{t(isApp ? 'blockedApp' : 'blocked', { app: PRODUCT_NAME })}</p>
      <ol className={styles.steps}>
        <li>
          <div>{isApp ? t('blockedApp1') : t.rich('blocked1', { icon: icon('sliders') })}</div>
        </li>
        <li>
          <div>{isApp ? t('blockedApp2', { name: PRODUCT_NAME }) : t('blocked2')}</div>
        </li>
      </ol>
      <p className={styles.small}>{isApp ? t('blockedAppAfter') : t('blockedAfter')}</p>
    </Part>
  );
}

function Unsupported() {
  const t = useTranslations('push');
  return (
    <Part title={t('thisDevice')}>
      <p>{t('unsupported')}</p>
    </Part>
  );
}

function InstallFirst() {
  const t = useTranslations('push');
  return (
    <>
      <p>{t('install')}</p>
      <ol className={styles.steps}>
        <li>
          <div>
            {t.rich('install1', { icon: icon('share') })}
            <span className={styles.small}>{t.rich('install1Hint', { icon: icon('dots') })}</span>
          </div>
        </li>
        <li>
          <div>{t.rich('install2', { icon: icon('addBox') })}</div>
        </li>
        <li>
          <div>
            {t('install3', { name: PRODUCT_NAME })}
            <span className={styles.small}>{t('install3Hint')}</span>
          </div>
        </li>
        <li>
          <div>{t('install4')}</div>
        </li>
      </ol>
      <div className={styles.small}>
        <p>
          <strong>{t('otherApp')}</strong> {t('otherAppHint')}
        </p>
        <p>
          <strong>{t('noEntry')}</strong> {t('noEntryHint')}
        </p>
      </div>
    </>
  );
}
