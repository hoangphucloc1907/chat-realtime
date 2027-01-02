// Draws the PNG icons in public/icons/. Android and iOS take no SVG. Usage: npm run icons (needs the Chromium of Playwright).
import { writeFileSync } from 'node:fs';
import { chromium } from '@playwright/test';
import { iconSvg, PNG_ICONS } from './icon.ts';

const browser = await chromium.launch();
for (const { file, size } of PNG_ICONS) {
  const page = await browser.newPage({ viewport: { width: size, height: size } });
  await page.setContent(`<style>body{margin:0}svg{display:block}</style>${iconSvg()}`);
  writeFileSync(new URL(`../public/icons/${file}`, import.meta.url), await page.screenshot());
  await page.close();
}
await browser.close();
