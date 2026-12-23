import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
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
    await page.locator('[data-seat] .chip:enabled').last().click();
    await page.locator('.emoji-menu-enter button').first().evaluate((button, count) => {
        for (let i = 0; i < count; i++) button.click();
    }, clicks);
    await page.locator('.emoji-menu-enter').waitFor({ state: 'detached' });
}

async function checkLayout(page, width, height = 800) {
    await page.setViewportSize({ width, height });
    await checkSeats(page);
    const layout = await page.evaluate(() => {
        const cards = [...document.querySelectorAll('.perspective-card')];
        const rects = cards.map(card => card.getBoundingClientRect());
        return {
            overflow: document.documentElement.scrollWidth > innerWidth,
            count: cards.length,
            fits: rects.every(r => r.left >= 0 && r.right <= innerWidth && r.width >= 44 && r.height >= 44),
            rows: new Set(cards.map(card => card.offsetTop)).size,
            covered: cards.filter(card => {
                const r = card.querySelector('.rank').getBoundingClientRect();
                return !card.contains(document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2));
            }).map(card => card.ariaLabel)
        };
    });
    assert.equal(layout.overflow, false, 'Horizontal overflow at ' + width);
    assert.equal(layout.count, 13);
    assert.ok(layout.fits, 'Card size or clipping at ' + width);
    assert.deepEqual(layout.covered, [], 'Inaccessible card ranks at ' + width);
    assert.equal(layout.rows, width <= 704 ? 2 : 1);
}

async function checkSeats(page) {
    await page.evaluate(() => Promise.allSettled(document.getAnimations()
        .filter(a => a.effect.getTiming().iterations !== Infinity).map(a => a.finished)));
    const collisions = await page.evaluate(() => {
        const controls = document.querySelector('.round').getBoundingClientRect();
        return [...document.querySelectorAll('.seat .tiny, .seat .nickname')]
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
        .filter(a => a.effect.getTiming().iterations !== Infinity).map(a => a.finished)));
    await page.screenshot({ path: join(process.env.PREVIEW_DIR, name + '.png') });
}

// Compare the same stable region in one browser run, independent of OS fonts and scaling.
async function captureRegion(locator, name) {
    const snapshot = () => locator.screenshot({ animations: 'disabled' });
    const before = await snapshot();
    return async () => {
        const after = await snapshot();
        if (before.equals(after)) return;
        if (process.env.DIFF_DIR) {
            await mkdir(process.env.DIFF_DIR, { recursive: true });
            await writeFile(join(process.env.DIFF_DIR, name + '-before.png'), before);
            await writeFile(join(process.env.DIFF_DIR, name + '-after.png'), after);
        }
        assert.fail('Unexpected visual change in ' + name);
    };
}

async function checkTable(browser, errors, api, url) {
    const page = await newPlayer(browser, errors);
    await page.setViewportSize({ width: 1440, height: 810 });
    await page.goto(url);
    await page.locator('button[type=submit]:enabled').waitFor();
    const fonts = await page.evaluate(async () => {
        await document.fonts.ready;
        return [...document.fonts].filter(font => font.status === 'loaded').map(font => font.family);
    });
    for (const family of ['Nunito', 'Fredoka'])
        assert.ok(fonts.includes(family), 'Missing local font: ' + family);
    await preview(page, 'home');
    if (process.env.PREVIEW_DIR) {
        await page.setViewportSize({ width: 390, height: 844 });
        await preview(page, 'mobile');
        await page.setViewportSize({ width: 1440, height: 810 });
    }
    await page.getByPlaceholder('e.g. Sprint 24 Planning').fill('Sprint 24');
    await page.getByPlaceholder('Enter your name').fill('Sam');
    await page.locator('button[type=submit]').click();
    await page.getByText('Start round').waitFor();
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
    async function voteAll(estimates = ['5']) {
        for (const [index, { token }] of players.entries()) {
            const vote = await page.request.post(endpoint + '/sessions/current/votes', {
                headers: { 'X-Participant-Token': token }, data: { value: estimates[index % estimates.length] }
            });
            assert.ok(vote.ok());
        }
    }
    for (const name of ['Mia', 'Leo']) players.push(await addPlayer(name));
    const title = page.getByLabel('Story title', { exact: true });
    const addTitle = page.getByRole('button', { name: 'Add story title' });
    assert.equal(await title.count(), 0);
    await addTitle.waitFor();
    await page.getByText('Start round').click();
    await page.locator('.perspective-card').first().waitFor();
    await checkSeats(page);
    assert.equal(await page.locator('.story h2').innerText(), 'Planning poker');
    const revealCards = page.getByRole('button', { name: 'Reveal cards' });
    assert.equal(await revealCards.count(), 0);
    await voteAll();
    await page.getByRole('button', { name: 'Vote 5', exact: true }).click();
    await revealCards.waitFor();
    players.push(await addPlayer('Liv'));
    assert.equal(await revealCards.count(), 0);
    await preview(page, 'four');
    const names = () => page.locator('[data-seat] .chip').evaluateAll(nodes => nodes.map(n => n.title));
    const original = await names();
    await voteAll();
    await page.locator('.tiny.closed').nth(3).waitFor();
    await page.getByText('Reveal cards').click();
    await page.locator('.tiny.shown').nth(3).waitFor();
    await checkSeats(page);
    assert.equal(await page.locator('.revote').count(), 0);
    await preview(page, 'four-results');
    for (const width of [320, 390, 768, 820, 1440]) {
        await page.setViewportSize({ width, height: 800 });
        await checkSeats(page);
    }
    assert.equal(await title.count(), 0);
    await addTitle.click();
    await page.waitForFunction(() => document.activeElement.matches('.start input'));
    await title.fill('Discard this');
    await title.press('Escape');
    await addTitle.waitFor();
    assert.equal(await title.count(), 0);
    await addTitle.click();
    assert.equal(await title.inputValue(), '');
    await title.fill('  Dark mode  ');
    await title.press('Enter');
    await page.locator('.perspective-card').first().waitFor();
    await page.getByRole('heading', { name: 'Dark mode', exact: true }).waitFor();
    for (const name of ['Max', 'Zoe', 'Ben', 'Tom', 'Nina', 'Noa', 'Ari', 'Pip']) players.push(await addPlayer(name));

    const before = await names();
    assert.equal(new Set(before).size, 12);
    assert.deepEqual(original.filter(name => before.includes(name)), original);
    await voteAll(['5', '3', '5', '8', '5']);
    await page.locator('.tiny.closed').nth(10).waitFor();
    assert.equal(await revealCards.count(), 0);
    await preview(page, 'table');
    await checkLayout(page, 1280, 640);
    await checkLayout(page, 320, 568);
    await checkLayout(page, 705, 720);
    for (const width of [320, 390, 768, 820, 1440]) {
        await checkLayout(page, width);
        await checkSeats(page);
        if (width === 390 || width === 820) await preview(page, 'table-' + width);
    }
    await page.getByRole('button', { name: 'Vote 8', exact: true }).click();
    await page.getByText('Your vote · 8').waitFor();
    await page.getByRole('button', { name: 'Vote 5', exact: true }).click();
    await page.getByText('Your vote · 5').waitFor();
    await page.locator('.tiny.closed').nth(11).waitFor();
    await preview(page, 'selected');
    const reveal = await page.locator('.reveal').boundingBox();
    await page.getByText('Reveal cards').click();
    await page.locator('.tiny.shown').nth(11).waitFor();
    assert.deepEqual(await names(), before);
    await checkSeats(page);
    const next = await page.locator('.reveal').boundingBox();
    assert.ok(Math.abs(reveal.y - next.y) < 2, 'Moderator action moved during reveal');
    assert.equal(await page.locator('.choice[inert]').count(), 1);
    assert.equal((await page.locator('.choice').boundingBox()).height, 0);
    await page.getByRole('button', { name: 'Vote again' }).waitFor();
    await preview(page, 'results');
    assert.equal(await page.locator('.me .shown').innerText(), '5');
    assert.equal(await title.count(), 0);
    await page.setViewportSize({ width: 320, height: 568 });
    await checkSeats(page);
    const lastSeat = await page.locator('.south .nickname').last().boundingBox();
    assert.ok(lastSeat.y + lastSeat.height <= 568, 'Bottom row clipped on a short phone');
    for (const width of [320, 390, 705, 768, 820, 1440]) {
        await page.setViewportSize({ width, height: 800 });
        await checkSeats(page);
        if (width === 390) await preview(page, 'results-mobile');
        const checkResults = [390, 1440].includes(width)
            ? await captureRegion(page.locator('.round .stats'), 'results-' + width) : null;
        await addTitle.click();
        await title.fill('Export to CSV');
        await checkSeats(page);
        if ([390, 705, 1440].includes(width)) await preview(page, 'next-story-' + width);
        await page.getByRole('button', { name: 'Cancel', exact: true }).click();
        await addTitle.waitFor();
        if (checkResults) await checkResults();
    }
    await page.getByRole('button', { name: 'New round' }).click();
    await page.locator('.perspective-card').first().waitFor();
    assert.equal(await page.locator('.story h2').innerText(), 'Planning poker');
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
    await page.locator('.tiny.pending').nth(11).waitFor();
    await page.getByRole('button', { name: 'Vote 8', exact: true }).click();
    await page.waitForFunction(() => window.throwsSeen >= 1);
    await preview(page, 'demo-round');
    await page.locator('.tiny.closed').nth(11).waitFor({ timeout: 22000 });
    assert.equal(await page.locator('.tiny.shown').count(), 0);
    await page.locator('.tiny.shown').nth(11).waitFor();
    assert.equal(await page.locator('.me .shown').innerText(), '8');
    await page.getByRole('button', { name: 'Vote again' }).waitFor();
    await preview(page, 'demo-results');
    await page.getByRole('heading', { name: 'Export to CSV' }).waitFor();
    await page.locator('.tiny.shown').nth(11).waitFor({ timeout: 32000 });
    assert.equal(await page.locator('.stats .average').innerText(), '5');
    assert.equal(await page.evaluate(() => window.throwsSeen), 4);
    await page.getByRole('button', { name: 'Autoplay' }).click();
    await page.getByText('Play again').click();
    await page.locator('.tiny.closed').nth(10).waitFor({ timeout: 25000 });
    assert.equal(await page.getByText('Reveal cards').count(), 0);
    await page.getByRole('button', { name: 'Vote 13', exact: true }).click();
    await page.getByText('Reveal cards').click();
    await page.getByText('Next round').waitFor();
    assert.equal(await page.locator('.me .shown').innerText(), '13');

    // At full desktop font size both regions used to overflow by two pixels.
    await page.setViewportSize({ width: 2560, height: 1289 });
    await checkSeats(page);
    assert.equal(await page.locator('.story h2').innerText(), 'Google sign-in');
    assert.equal(await page.locator('.distribution .tally').count(), 4);
    for (const selector of ['.story h2', '.distribution']) {
        const fits = await page.locator(selector).evaluate(node =>
            node.scrollHeight <= node.clientHeight && node.scrollWidth <= node.clientWidth);
        assert.ok(fits, 'Unexpected overflow in ' + selector);
    }
    // Allow the automatic advance deadline to pass with autoplay off.
    await new Promise(resolve => setTimeout(resolve, 7500));
    assert.ok(await page.getByText('Next round').isVisible());
    await page.getByRole('button', { name: 'Autoplay' }).click();
    await page.getByRole('heading', { name: 'Export to CSV' }).waitFor();
    assert.deepEqual(errors, []);
    await page.close();
}

async function checkStatistics(browser, errors, api, url) {
    const page = await newPlayer(browser, errors);
    await page.setViewportSize({ width: 1440, height: 810 });
    await page.goto(url);
    const values = page.locator('.totals b');
    await page.waitForFunction(() => document.querySelector('.totals b')?.textContent === '0');
    assert.deepEqual(await values.allTextContents(), ['0', '0', '0']);
    const name = page.getByPlaceholder('Enter your name');
    await name.fill('Sam');
    const created = await page.request.post(api + '/api/tables', {
        data: { tableName: 'Sprint', moderatorName: 'Mia' }
    });
    assert.ok(created.ok());
    const { tableId } = await created.json();
    for (const displayName of ['Lea', 'Leo']) {
        const joined = await page.request.post(api + '/api/tables/' + tableId + '/participants', {
            data: { displayName, isObserver: displayName === 'Leo' }
        });
        assert.ok(joined.ok());
    }
    const stats = await (await page.request.get(api + '/api/stats')).json();
    assert.deepEqual(stats, { totalTablesCreated: 1, totalPlayersConnected: 3, maxSimultaneousUsersAtTable: 3 });
    // Allow two 10s polling intervals on busy runners. Require two distinct automatic updates.
    async function expectTotals(expected) {
        await page.waitForFunction(expected =>
            [...document.querySelectorAll('.totals b')].map(b => b.textContent).join() === expected.join(),
            expected, { timeout: 25000 });
    }
    await expectTotals(['1', '3', '3']);
    const second = await page.request.post(api + '/api/tables', {
        data: { tableName: 'Next sprint', moderatorName: 'Ana' }
    });
    assert.ok(second.ok());
    await expectTotals(['2', '4', '3']);
    assert.equal(await name.inputValue(), 'Sam');
    await preview(page, 'stats');
    for (const width of [320, 390, 704, 768]) {
        await page.setViewportSize({ width, height: 844 });
        assert.equal(await values.filter({ visible: true }).count(), 3);
        assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
        if (width === 390) await preview(page, 'stats-mobile');
    }
    assert.deepEqual(errors, []);
    await page.close();
}

async function checkReconnect(alice, bob, api) {
    // Interrupt the real Blazor transport, leaving the browser and the server running.
    let socket;
    let pause;
    await bob.routeWebSocket(/\/_blazor\?/, async ws => {
        if (pause) await pause.promise;
        socket = { ws, server: ws.connectToServer() };
    });
    await joinPair(alice, bob);
    await alice.getByText('Start round').click();
    const hostCard = alice.getByRole('button', { name: 'Vote 3', exact: true });
    await hostCard.waitFor();
    await bob.getByRole('button', { name: 'Vote 5', exact: true }).click();
    await bob.getByText('Your vote · 5').waitFor();
    await alice.locator('.tiny.closed').waitFor();
    const seat = await bob.locator('.me[data-seat]').getAttribute('data-seat');
    const before = socket;
    // Keep Bob offline until Alice's vote is committed, so recovery must fetch the missed vote.
    pause = Promise.withResolvers();
    try {
        await Promise.all([socket.server.close(), socket.ws.close({ code: 4001, reason: 'Connection interrupted' })]);
        await hostCard.click();
        await alice.getByText('Reveal cards').waitFor();
    } finally {
        pause.resolve();
    }
    await bob.locator('.tiny.closed').nth(1).waitFor();
    assert.notEqual(socket, before, 'Blazor must open a new WebSocket');
    assert.equal(await bob.locator('.me[data-seat]').getAttribute('data-seat'), seat);
    assert.equal(await bob.locator('.deck [aria-pressed=true]').innerText(), '5');
    await bob.getByRole('button', { name: 'Vote 8', exact: true }).click();
    await bob.getByText('Your vote · 8').waitFor();
    await alice.getByText('Reveal cards').click();
    await bob.locator('.me .shown').waitFor();
    assert.equal(await bob.locator('.me .shown').innerText(), '8');
    assert.equal(await alice.locator('.count b').innerText(), '2 / 2');
    const stats = await alice.request.get(api + '/api/stats');
    assert.equal((await stats.json()).totalPlayersConnected, 2);
}

async function playGame(t, launch, scenario = 'game') {
    const demo = scenario === 'demo';
    const cleanup = [];
    t.after(async () => {
        for (const close of cleanup.reverse()) await close();
    });
    const root = await mkdtemp(join(tmpdir(), 'poker-browser-'));
    cleanup.push(() => rm(root, { recursive: true, force: true }));
    const api = await startServer(cleanup, 'Api', { ASPNETCORE_CONTENTROOT: root });
    const url = await startServer(cleanup, 'Client', { ApiBaseUrl: api + '/', EnableTableDemo: String(demo) });
    const browser = await launch(root);
    t.diagnostic('Browser version ' + browser.version());
    cleanup.push(() => browser.close());
    const errors = [];
    if (scenario === 'stats') return checkStatistics(browser, errors, api, url);
    if (demo) return playDemo(browser, url, errors);
    if (scenario === 'game')
        await t.test('Felt table, hands and results for 1, 4 and 12 players', () =>
            checkTable(browser, errors, api, url));
    const alice = await newPlayer(browser, errors);
    const bob = await newPlayer(browser, errors);

    await alice.goto(url);
    await alice.locator('button[type=submit]:enabled').first().waitFor();
    await alice.getByPlaceholder('e.g. Sprint 24 Planning').fill('Test');
    await alice.getByPlaceholder('Enter your name').first().fill('Alice');
    await alice.locator('button[type=submit]').first().click();
    await alice.getByText('Start round').waitFor();
    if (scenario === 'reconnect') {
        await checkReconnect(alice, bob, api);
        assert.deepEqual(errors, []);
        return;
    }
    await joinPair(alice, bob);
    await checkMultiplayer(alice, bob, errors);
}

async function joinPair(alice, bob) {
    await bob.goto(alice.url());
    await bob.locator('button[type=submit]:enabled').waitFor();
    await bob.getByPlaceholder('Your Name').fill('Bob');
    await bob.getByText('Join Now').click();
    await alice.getByText('Participants (2)').waitFor();
    await bob.locator('[data-seat]').nth(1).waitFor();
}

async function checkMultiplayer(alice, bob, errors) {
    const identities = page => page.locator('[data-seat]').evaluateAll(seats =>
        Object.fromEntries(seats.map(seat => [seat.dataset.seat, seat.querySelector('.chip').title])));
    assert.deepEqual(await identities(alice), await identities(bob));
    const addTitle = alice.getByRole('button', { name: 'Add story title' });
    const story = alice.getByLabel('Story title', { exact: true });
    await addTitle.click();
    await alice.waitForFunction(() => document.activeElement.matches('.start input'));
    await story.fill('Export CSV');
    await preview(alice, 'lobby-title');
    for (const width of [320, 390]) {
        await alice.setViewportSize({ width, height: 844 });
        await checkSeats(alice);
        const count = await alice.locator('.count > span').boundingBox();
        assert.ok(count.x + count.width <= width, 'Lobby counter clipped at ' + width);
        await preview(alice, 'lobby-title-' + width);
    }
    await story.press('Enter');
    await alice.setViewportSize({ width: 1440, height: 1080 });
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
        await alice.locator('[data-seat] .chip:enabled').last().click();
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
    await alice.getByRole('button', { name: 'Vote 3', exact: true }).click();
    await alice.locator('.me .closed').waitFor();
    assert.equal(await alice.getByText('Reveal cards').count(), 0);
    await bob.getByRole('button', { name: 'Vote 5', exact: true }).click();
    await alice.locator('.tiny.closed').nth(1).waitFor();
    assert.equal(await bob.getByText('Reveal cards').count(), 0);
    await alice.locator('button:has-text("Reveal cards")').click();
    for (const page of [alice, bob]) await page.getByText('Vote Distribution').waitFor();
    assert.equal(await bob.locator('.revote').count(), 0);
    await alice.getByRole('button', { name: 'Vote again' }).click();
    for (const page of [alice, bob]) {
        await page.locator('.perspective-card').first().waitFor();
        await page.locator('.cap').getByText('Attempt 2').waitFor();
        assert.equal(await page.locator('.cap b').first().textContent(), 'Round 1');
        assert.equal(await page.locator('.story h2').innerText(), 'Export CSV');
        assert.equal(await page.locator('.tiny.pending').count(), 2);
        assert.equal(await page.locator('.deck [aria-pressed=true]').count(), 0);
        assert.equal(await page.locator('#history details').count(), 1);
    }
    await alice.setViewportSize({ width: 1440, height: 810 });
    await preview(alice, 'revote');
    await alice.setViewportSize({ width: 320, height: 700 });
    await preview(alice, 'revote-mobile');
    await alice.setViewportSize({ width: 1440, height: 810 });
    for (const page of [alice, bob]) await page.getByRole('button', { name: 'Vote 8', exact: true }).click();
    await alice.locator('.tiny.closed').nth(1).waitFor();
    await alice.getByText('Reveal cards').click();
    for (const page of [alice, bob]) {
        await page.getByText('Unanimous!').waitFor();
        assert.equal(await page.locator('.revote').count(), 0);
        assert.equal(await page.locator('.history-round').count(), 1);
        assert.equal(await page.locator('#history details').count(), 2);
    }
    await bob.setViewportSize({ width: 1440, height: 810 });
    await bob.getByRole('button', { name: 'History' }).click();
    await bob.locator('#history').getByText('Export CSV').waitFor();
    const attempts = bob.locator('#history summary');
    assert.deepEqual(await attempts.locator('strong').allTextContents(), ['Avg. 8', 'Avg. 4']);
    await attempts.last().click();
    assert.deepEqual(await bob.locator('#history details[open] .history-vote b').allTextContents(), ['3', '5']);
    await preview(bob, 'history');
    await bob.keyboard.press('Escape');
    await bob.locator('#history').waitFor({ state: 'hidden' });
    const counter = bob.locator('.count');
    const checkCounter = await captureRegion(counter, 'results-counter');
    await alice.close();
    await bob.getByRole('button', { name: 'New round' }).waitFor();
    assert.equal(await bob.locator('[data-seat]').count(), 1);
    assert.equal(await counter.locator('b').innerText(), '2 / 2');
    await checkCounter();
    await bob.locator('button:has-text("New round")').click();
    await bob.locator('.perspective-card').first().waitFor();
    assert.equal(await counter.locator('b').innerText(), '0 / 1');
    assert.equal(await bob.locator('.cap b').innerText(), 'ROUND 2');
    assert.equal(await bob.locator('#history details').count(), 2);
    assert.deepEqual(errors, []);
}

const browsers = (process.env.BROWSERS ?? 'chromium,firefox,webkit').split(',');
for (const name of browsers.map(value => value.trim())) {
    if (!Object.hasOwn(launchers, name)) throw new Error('Unknown browser ' + name);
    test(`${name} - reconnect during voting`, t => playGame(t, launchers[name], 'reconnect'));
    test(`${name} - homepage statistics refresh across sessions`, t => playGame(t, launchers[name], 'stats'));
    if (process.env.TEST_DEMO)
        test(`${name} - live demo, manual override and replay`, t => playGame(t, launchers[name], 'demo'));
    test(`${name} - rapid throws, JS failure, recovery, vote and moderator change`,
        t => playGame(t, launchers[name]));
}
