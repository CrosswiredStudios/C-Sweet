// Observer only. Drive the normal entry with trusted input, without a scenario seed.
await page.goto(origin);
const { x, y } = await page.evaluate(() => {
  const { viewport, world, ctx } = window.prismApp;
  const x = Math.floor(viewport.width * 0.33), y = viewport.height - 30;
  const pixel = (a,b) => [...ctx.getImageData(a,b,1,1).data].slice(0,3).join(',');
  const boot = JSON.stringify(world.ball);
  const center = world.paddle.centerX;
  const sample = window.qaJourney = { center, moves: [], boot, x };
  window.addEventListener('pointermove', e => sample.moves.push([e.clientX, world.paddle.centerX]));
  window.prismApp.addDrawCallback(() => {
    if (!world.launched && world.paddle.centerX === x && !sample.baseline) {
      sample.baseline = pixel(x+12,y-9);
      sample.paddle = pixel(x,y+6);
    }
    if (world.launched && !sample.contact) {
      sample.contact = pixel(x+12,y-9);
      sample.ball = pixel(world.ball.position.x,world.ball.position.y);
    }
    if (sample.contact && !world.launched) {
      sample.reset = { fresh: boot === JSON.stringify(world.ball), launched:world.launched, pointerX:world.paddle.centerX,
        ball: pixel(world.ball.position.x,world.ball.position.y), paddle: pixel(world.paddle.centerX+42,y+6),
        launches: window.prismLaunchInput.launches(), restores: window.prismRestart.restores() };
    }
  });
  window.addEventListener('keydown', e => {
    if (e.code === 'Space') queueMicrotask(() => {
      sample.tick = world.tick;
      sample.entries = window.prismSimulation.trajectoryLog.entries().length;
    });
  });
  return { x, y };
});
await page.mouse.move(x+100,y);
await page.mouse.move(x,y);
await page.waitForFunction(() => window.qaJourney.baseline);
await page.mouse.click(x,y);
await page.waitForFunction(() => window.qaJourney.contact && window.prismApp.world.launched &&
  window.prismApp.world.ball.position.y < window.prismApp.viewport.height - 60);
await page.keyboard.press('Space');
await page.waitForFunction(() => window.qaJourney.reset);
const s = await page.evaluate(() => window.qaJourney);
const played = s.moves.length >= 2 && s.moves.every(([a,b]) => a === b) && s.paddle === '232,236,247';
const glow = Number(s.contact.split(',')[2]) > Number(s.baseline.split(',')[2])+15;
const restored = s.tick === 0 && s.entries === 0 && s.reset.fresh && !s.reset.launched && s.reset.restores === 1 &&
  s.reset.launches === 1 && s.reset.ball === '255,209,102' && s.reset.paddle === '232,236,247';
check('Normal entry, direct pointer tracking, launch contact glow then one Space reset',
  played && glow && restored, JSON.stringify(s), {criterion:0});
check('Local Chromium play through pointer, launch and reset', played && restored, JSON.stringify(s), {criterion:1});
check('Playing the rendered foundation in Chromium', played && restored, JSON.stringify(s), {criterion:2});
check('One Space in play restores ball and paddle pixels, tick and log without relaunch',
  restored, JSON.stringify(s), {criterion:3});
// Separately reproduce the committed scenario. Never use it to prove the normal entry journey.
await page.goto(origin+'/?csweet-scenarios');
const scenario = await page.evaluate(async () => (await window.csweetScenarios.run()).scenarios.find(s => s.id==='restart'));
check('Committed restart scenario recorded all eight checks', scenario.checks.length === 8 &&
  scenario.checks.every(c => c.passed ?? (JSON.stringify(c.observed) === JSON.stringify(c.expected))),
  JSON.stringify(scenario.checks.map(c => c.name)), {criterion:3});
