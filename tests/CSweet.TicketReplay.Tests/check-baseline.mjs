// Run on disposable copies of the two #15 submissions inside the offline Node image.
import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { spawnSync } from 'node:child_process';
import { performance } from 'node:perf_hooks';

for (const cwd of process.argv.slice(2)) {
  const start = performance.now();
  const path = join(cwd, 'src/main.ts');
  const original = await readFile(path, 'utf8');
  if (original.split('if (!gl) {').length !== 2) throw Error('Expected one context guard.');
  const check = () => spawnSync(process.execPath, ['scripts/verify-setup.mjs'], {cwd, encoding:'utf8', timeout:30000});
  const clean = check();
  try {
    await writeFile(path, original.replace('if (!gl) {','if (gl) {'));
    const broken = check();
    console.log(JSON.stringify({cwd, clean:clean.status, invertedGuard:broken.status,
      diagnostic:broken.stderr.trim().slice(0,400), seconds:(performance.now()-start)/1000}));
  } finally { await writeFile(path, original); }
}
