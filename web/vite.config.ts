import babel from '@rolldown/plugin-babel';
import react, { reactCompilerPreset } from '@vitejs/plugin-react';
import { defineConfig } from 'vite';

// CG-62: React Compiler memoises automatically; use the Babel version (stable) instead of the Rust version (experimental).
export default defineConfig({
  plugins: [react(), babel({ presets: [reactCompilerPreset()] })],
});
