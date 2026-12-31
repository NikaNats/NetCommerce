/**
 * Starts demo/api.mjs and the storefront against it. By default the storefront is the
 * development server. With REDIS_URL set, `node demo/start.mjs --built` runs the production
 * build instead (made beforehand with `node demo/start.mjs --build`), for measuring speed.
 */
import { spawn } from 'node:child_process';

import { demoEnv, PORT } from './env.mjs';

const next = (...args) =>
  spawn(process.execPath, ['node_modules/next/dist/bin/next', ...args], { stdio: 'inherit', env: demoEnv });

if (process.argv.includes('--build')) {
  next('build').on('exit', (code) => process.exit(code ?? 1));
} else {
  const children = [
    spawn(process.execPath, ['demo/api.mjs'], { stdio: 'inherit', env: demoEnv }),
    next(process.argv.includes('--built') ? 'start' : 'dev', '--port', String(PORT)),
  ];
  const stop = (code = 0) => {
    for (const child of children) child.kill();
    process.exit(code);
  };
  for (const child of children) child.on('exit', (code) => stop(code ?? 1));
  process.on('SIGINT', () => stop());
  process.on('SIGTERM', () => stop());
}
