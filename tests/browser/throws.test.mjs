import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { chromium, firefox, webkit } from 'playwright-core';

const launchers = {
    chromium: () => chromium.launch({ chromiumSandbox: true }),
    chrome: () => chromium.launch({ channel: 'chrome', chromiumSandbox: true }),
    msedge: () => chromium.launch({
        channel: 'msedge',
        chromiumSandbox: true,
        executablePath: process.env.EDGE_EXECUTABLE
    }),
    firefox: root => firefox.launch({
        timeout: 45000,
        env: { ...process.env, MOZ_APP_DATA: root, MOZ_LOCAL_APP_DATA: root }
    }),
    webkit: () => webkit.launch({ timeout: 45000 })
};

async function startServer(cleanup, name, env) {
    const project = 'PokerFace.' + name;
    const server = spawn('dotnet', ['bin/Debug/net10.0/' + project + '.dll', '--urls', 'http://127.0.0.1:0'], {
        cwd: new URL('../../src/' + project + '/', import.meta.url),
        env: { ...process.env, ASPNETCORE_ENVIRONMENT: 'Development', ...env },
        stdio: ['ignore', 'pipe', 'inherit']
    });
    if (process.env.DEBUG_TEST) server.stdout.pipe(process.stdout);
    const stopped = new Promise(resolve => server.once('close', resolve));
    cleanup.push(async () => {
        server.kill();
        await stopped;
    });
    return new Promise((resolve, reject) => {
        let log = '';
        const timeout = setTimeout(() => reject(new Error(project + ' startup timed out')), 15000);
        server.once('error', reject);
        server.once('close', () => {
            clearTimeout(timeout);
            reject(new Error(project + ' stopped during startup'));
        });
        function onData(data) {
            log += data;
            const url = log.match(/Now listening on: (http:\/\/127\.0\.0\.1:\d+)/)?.[1];
            if (url) {
                clearTimeout(timeout);
                resolve(url);
                server.stdout.off('data', onData);
            }
        }
        server.stdout.on('data', onData);
    });
}

async function newPlayer(browser, errors) {
    const page = await browser.newPage({ viewport: { width: 1440, height: 1080 } });
    page.setDefaultTimeout(15000);
    page.on('pageerror', error => errors.push(error.message));
    page.on('crash', () => errors.push('Browser page crashed'));
    if (process.env.DEBUG_TEST) page.on('console', message => console.log(message.text()));
    await page.addInitScript(() => {
        window.audioContexts = 0;
        window.AudioContext = class extends (window.AudioContext || window.webkitAudioContext) {
            constructor() {
                super();
                window.audioContexts++;
            }
        };
        window.throwsSeen = 0;
        window.peak = 0;
        new MutationObserver(entries => {
            window.peak = Math.max(window.peak, document.querySelectorAll('.emoji-projectile').length);
            for (const entry of entries) {
                for (const node of entry.addedNodes) {
                    if (node.classList?.contains('emoji-projectile')) window.throwsSeen++;
                }
            }
        }).observe(document, { childList: true, subtree: true });
    });
    return page;
}

async function burst(page, clicks) {
    await page.locator('[data-seat] .cursor-pointer').last().click();
    await page.locator('.emoji-menu-enter button').first().evaluate((button, count) => {
        for (let i = 0; i < count; i++) button.click();
    }, clicks);
    await page.locator('.emoji-menu-enter').waitFor({ state: 'detached' });
}

async function checkLayout(page, width) {
    await page.setViewportSize({ width, height: 800 });
    const layout = await page.evaluate(() => {
        const cards = [...document.querySelectorAll('.perspective-card')];
        const rects = cards.map(card => card.getBoundingClientRect());
        return {
            overflow: document.documentElement.scrollWidth > innerWidth,
            count: cards.length,
            fits: rects.every(r => r.left >= 0 && r.right <= innerWidth && r.width >= 44 && r.height >= 44),
            rows: new Set(rects.map(r => r.top)).size
        };
    });
    assert.equal(layout.overflow, false, 'Horizontal overflow at ' + width);
    assert.equal(layout.count, 13);
    assert.ok(layout.fits, 'Card size or clipping at ' + width);
    assert.equal(layout.rows > 1, width <= 790);
}

async function checkSeats(page) {
    await page.evaluate(() => Promise.allSettled(document.getAnimations()
        .filter(a => a.animationName === 'flip' || a.animationName === 'jump').map(a => a.finished)));
    const collisions = await page.evaluate(() => {
        const controls = document.querySelector('.round').getBoundingClientRect();
        return [...document.querySelectorAll('.seat .mini, .seat .nickname, .seat .mascot')]
            .filter(node => {
                const rect = node.getBoundingClientRect();
                return rect.left < controls.right && rect.right > controls.left &&
                    rect.bottom > controls.top && rect.top < controls.bottom;
            }).map(node => [node.className, node.getBoundingClientRect().toJSON(), controls.toJSON()]);
    });
    assert.deepEqual(collisions, [], 'Seat overlap at ' + JSON.stringify(page.viewportSize()));
}

async function preview(page, name) {
    if (!process.env.PREVIEW_DIR) return;
    await page.evaluate(() => document.fonts.ready);
    await page.waitForLoadState('networkidle');
    await page.evaluate(() => Promise.allSettled(document.getAnimations()
        .filter(a => a.animationName === 'flip').map(a => a.finished)));
    await page.screenshot({ path: join(process.env.PREVIEW_DIR, name + '.png') });
}

async function checkJungle(browser, errors, api, url) {
    const page = await newPlayer(browser, errors);
    await page.setViewportSize({ width: 1440, height: 810 });
    await page.goto(url);
    await page.locator('button[type=submit]:enabled').waitFor();
    await preview(page, 'home');
    if (process.env.PREVIEW_DIR) {
        await page.setViewportSize({ width: 390, height: 844 });
        await preview(page, 'mobile');
        await page.setViewportSize({ width: 1440, height: 810 });
    }
    await page.getByPlaceholder('e.g. Sprint 24 Planning').fill('Sprint 24');
    await page.getByPlaceholder('Enter your name').fill('Sam');
    await page.locator('button[type=submit]').click();
    await page.getByText('Start Round').waitFor();
    await checkSeats(page);
    await preview(page, 'lobby');
    const endpoint = api + '/api/tables/' + page.url().split('/').pop();
    async function addPlayer(displayName) {
        const response = await page.request.post(endpoint + '/participants', { data: { displayName } });
        assert.ok(response.ok());
        const player = await response.json();
        await page.locator(`[data-seat="${player.participantId}"]`).waitFor();
        return player;
    }
    const players = [];
    async function voteAll() {
        for (const { token } of players) {
            const vote = await page.request.post(endpoint + '/sessions/current/votes', {
                headers: { 'X-Participant-Token': token }, data: { value: '5' }
            });
            assert.ok(vote.ok());
        }
    }
    for (const name of ['Mia', 'Leo', 'Liv']) players.push(await addPlayer(name));
    await page.getByLabel('Story title').fill('Google sign-in');
    await page.getByText('Start Round').click();
    await page.locator('.perspective-card').first().waitFor();
    await checkSeats(page);
    await preview(page, 'four');
    const original = await page.locator('[data-seat] .mascot').evaluateAll(nodes => nodes.map(n => n.style.cssText));
    await voteAll();
    await page.getByRole('button', { name: 'Vote 5', exact: true }).click();
    await page.locator('.mascot.voted').nth(3).waitFor();
    await page.getByText('Reveal Cards').click();
    await page.locator('.mascot.cheer').nth(3).waitFor();
    await checkSeats(page);
    await preview(page, 'four-results');
    for (const width of [320, 390, 768, 820, 1440]) {
        await page.setViewportSize({ width, height: 800 });
        await checkSeats(page);
    }
    await page.getByLabel('Story title').fill('Dark mode');
    await page.getByText('New Round').click();
    await page.locator('.perspective-card').first().waitFor();
    for (const name of ['Max', 'Zoe', 'Ben', 'Tom', 'Nina', 'Noa', 'Ari', 'Pip']) players.push(await addPlayer(name));

    const avatars = () => page.locator('[data-seat] .mascot').evaluateAll(nodes => nodes.map(n => n.style.cssText));
    const before = await avatars();
    assert.equal(new Set(before).size, 12);
    assert.deepEqual(before.slice(0, 4), original);
    await voteAll();
    await page.locator('.mascot.voted').nth(10).waitFor();
    await preview(page, 'jungle');
    for (const width of [320, 390, 768, 820, 1440]) {
        await checkLayout(page, width);
        await checkSeats(page);
        if (width === 390 || width === 820) await preview(page, 'jungle-' + width);
    }
    await page.getByRole('button', { name: 'Vote 5', exact: true }).click();
    await page.locator('.mascot.voted').nth(11).waitFor();
    await page.getByText('Reveal Cards').click();
    await page.locator('.mascot.cheer').nth(11).waitFor();
    assert.deepEqual(await avatars(), before);
    await preview(page, 'results');
    for (const width of [320, 390, 768, 820, 1440]) {
        await page.setViewportSize({ width, height: 800 });
        await checkSeats(page);
    }
    await page.close();
}

async function playDemo(browser, url, errors) {
    const page = await newPlayer(browser, errors);
    await page.setViewportSize({ width: 1440, height: 810 });
    await page.goto(url + '/demo');
    await page.getByText('Start demo').waitFor();
    assert.equal(await page.locator('[data-seat]').count(), 12);
    await preview(page, 'demo');
    await page.getByText('Start demo').click();
    await page.locator('.mascot.thinking').nth(11).waitFor();
    await page.getByRole('button', { name: 'Vote 8', exact: true }).click();
    await page.waitForFunction(() => window.throwsSeen >= 1);
    await preview(page, 'demo-round');
    await page.locator('.mascot.voted').nth(11).waitFor({ timeout: 22000 });
    assert.equal(await page.locator('.mini.face').count(), 0);
    await page.locator('.mascot.surprise').nth(11).waitFor();
    assert.equal(await page.locator('.mine .face').innerText(), '8');
    await page.getByRole('heading', { name: 'Treehouse' }).waitFor();
    await page.locator('.mascot.cheer').nth(11).waitFor({ timeout: 32000 });
    assert.equal(await page.locator('.recap .average').innerText(), '5');
    assert.equal(await page.evaluate(() => window.throwsSeen), 4);
    await page.getByRole('button', { name: 'Autoplay' }).click();
    await page.getByText('Play again').click();
    await page.locator('.mascot.voted').first().waitFor();
    await page.getByText('Reveal Cards').click();
    await page.getByText('Next round').waitFor();
    assert.equal(await page.locator('.mine .face').count(), 0);
    // Allow the automatic advance deadline to pass with autoplay off.
    await new Promise(resolve => setTimeout(resolve, 7500));
    assert.ok(await page.getByText('Next round').isVisible());
    await page.getByRole('button', { name: 'Autoplay' }).click();
    await page.getByRole('heading', { name: 'Treehouse' }).waitFor();
    assert.deepEqual(errors, []);
    await page.close();
}

async function playGame(t, launch, demo = false) {
    const cleanup = [];
    t.after(async () => {
        for (const close of cleanup.reverse()) await close();
    });
    const root = await mkdtemp(join(tmpdir(), 'poker-browser-'));
    cleanup.push(() => rm(root, { recursive: true, force: true }));
    const api = await startServer(cleanup, 'Api', { ASPNETCORE_CONTENTROOT: root });
    const url = await startServer(cleanup, 'Client', { ApiBaseUrl: api + '/', EnableJungleDemo: String(demo) });
    const browser = await launch(root);
    t.diagnostic('Browser version ' + browser.version());
    cleanup.push(() => browser.close());
    const errors = [];
    if (demo) return playDemo(browser, url, errors);
    await t.test('Jungle seats, avatars and results for 1, 4 and 12 players', () =>
        checkJungle(browser, errors, api, url));
    const alice = await newPlayer(browser, errors);
    const bob = await newPlayer(browser, errors);

    await alice.goto(url);
    await alice.locator('button[type=submit]:enabled').first().waitFor();
    await alice.getByPlaceholder('e.g. Sprint 24 Planning').fill('Test');
    await alice.getByPlaceholder('Enter your name').first().fill('Alice');
    await alice.locator('button[type=submit]').first().click();
    await alice.getByText('Start Round').waitFor();
    await bob.goto(alice.url());
    await bob.locator('button[type=submit]:enabled').waitFor();
    await bob.getByPlaceholder('Your Name').fill('Bob');
    await bob.getByText('Join Now').click();
    await alice.getByText('Participants (2)').waitFor();
    await bob.locator('[data-seat]').nth(1).waitFor();
    const identities = page => page.locator('[data-seat]').evaluateAll(seats =>
        Object.fromEntries(seats.map(seat => [seat.dataset.seat, seat.querySelector('.mascot').style.cssText])));
    assert.deepEqual(await identities(alice), await identities(bob));
    await alice.getByLabel('Story title').fill('Export CSV');
    await alice.getByText('Start Round').click();
    for (const page of [alice, bob]) await page.locator('.perspective-card').first().waitFor();
    await bob.getByRole('heading', { name: 'Export CSV' }).waitFor();
    for (const width of [320, 390, 768, 820, 1440]) await checkLayout(bob, width);
    await bob.getByRole('button', { name: 'Your profile and effects' }).click();
    await bob.getByLabel('Animations').uncheck();
    await bob.locator('.game.still').waitFor();
    await bob.getByLabel('Animations').check();
    await bob.keyboard.press('Escape');
    await bob.locator('.game.still').waitFor({ state: 'detached' });

    await burst(alice, 1000);
    for (const page of [alice, bob]) {
        await page.waitForFunction(() => window.throwsSeen > 0);
        await page.waitForFunction(() => !document.querySelector('.emoji-projectile'));
        assert.ok(await page.evaluate(() => window.peak <= 12));
        assert.equal(await page.evaluate(() => window.audioContexts), 1);
    }

    // Keep reopening the real menu, so the first click cannot mask subsequent launches.
    const before = await bob.evaluate(() => window.throwsSeen);
    for (let i = 0; i < 12; i++) {
        await alice.locator('[data-seat] .cursor-pointer').last().click();
        await alice.locator('.emoji-menu-enter button').nth(i % 4).click();
        await alice.locator('.emoji-menu-enter').waitFor({ state: 'detached' });
        await bob.waitForFunction(count => window.throwsSeen >= count, before + i + 1);
        await new Promise(resolve => setTimeout(resolve, 150));
    }
    await bob.waitForFunction(() => !document.querySelector('.emoji-projectile'));
    assert.equal(await bob.evaluate(() => window.audioContexts), 1);

    // Exercise the receiving browser independently of the sender cooldown.
    const peak = await bob.evaluate(() => {
        const [from, to] = document.querySelectorAll('[data-seat]');
        const layer = document.querySelector('.throws');
        for (let i = 0; i < 100; i++)
            pokerEffects.throwEmoji(layer, from.dataset.seat, to.dataset.seat, '⚾');
        return layer.childElementCount;
    });
    assert.equal(peak, 12);
    await bob.waitForFunction(() => !document.querySelector('.emoji-projectile'));
    assert.equal(await bob.evaluate(() => window.audioContexts), 1);

    await bob.evaluate(() => {
        const layer = document.querySelector('.throws');
        layer.appendChild = () => {
            delete layer.appendChild;
            window.failedEffect = true;
            throw new Error('Simulated interop failure');
        };
    });
    await burst(alice, 100);
    await bob.waitForFunction(() => window.failedEffect);
    const prior = await bob.evaluate(() => window.throwsSeen);
    await new Promise(resolve => setTimeout(resolve, 200));
    await burst(alice, 1);
    await bob.waitForFunction(count => window.throwsSeen > count, prior);
    for (const page of [alice, bob]) await page.locator('.perspective-card').nth(3).click();
    await alice.locator('.card-back-pattern').nth(1).waitFor();
    await alice.locator('button:has-text("Reveal Cards")').click();
    for (const page of [alice, bob]) await page.getByText('Vote Distribution').waitFor();
    await bob.getByRole('button', { name: 'History' }).click();
    await bob.locator('#history').getByText('Export CSV').waitFor();
    await bob.keyboard.press('Escape');
    await alice.close();
    await bob.locator('button:has-text("New Round")').click();
    await bob.locator('.perspective-card').first().waitFor();
    assert.deepEqual(errors, []);
}

const browsers = (process.env.BROWSERS ?? 'chromium,firefox,webkit').split(',');
for (const name of browsers.map(value => value.trim())) {
    if (!Object.hasOwn(launchers, name)) throw new Error('Unknown browser ' + name);
    if (process.env.TEST_DEMO)
        test(`${name} - live demo, manual override and replay`, t => playGame(t, launchers[name], true));
    test(`${name} - rapid throws, JS failure, recovery, vote and moderator change`,
        t => playGame(t, launchers[name]));
}
