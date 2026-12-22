import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import postcss from 'postcss';
import tailwind from 'tailwindcss';
import { chromium, firefox, webkit } from 'playwright-core';

// Compile the actual layout utilities locally. With no CSS the avatars overlap the controls.
const sources = fileURLToPath(new URL('../../src/PokerFace.Client/Components/', import.meta.url));
const { css } = await postcss([tailwind({
    content: [join(sources, '**/*.razor')],
    theme: { extend: { colors: { primary: '#2e4da8', 'daze-orange': '#ec5b13' } } }
})]).process('@tailwind base; @tailwind utilities;', { from: undefined });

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
    // Keep the test local even when the layouts reference CDNs.
    await page.route('https://**', route => route.fulfill({
        contentType: route.request().resourceType() === 'script' ? 'application/javascript' : 'text/css',
        body: route.request().resourceType() === 'script' ? 'window.tailwind = {}' : ''
    }));
    await page.addInitScript(style => {
        document.addEventListener('DOMContentLoaded', () => {
            const node = document.createElement('style');
            node.textContent = style;
            document.head.appendChild(node);
        });
    }, css);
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

async function playGame(t, launch) {
    const cleanup = [];
    t.after(async () => {
        for (const close of cleanup.reverse()) await close();
    });
    const root = await mkdtemp(join(tmpdir(), 'poker-browser-'));
    cleanup.push(() => rm(root, { recursive: true, force: true }));
    const api = await startServer(cleanup, 'Api', { ASPNETCORE_CONTENTROOT: root });
    const url = await startServer(cleanup, 'Client', { ApiBaseUrl: api + '/' });
    const browser = await launch(root);
    t.diagnostic('Browser version ' + browser.version());
    cleanup.push(() => browser.close());
    const errors = [];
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
    await alice.getByText('Start Round').click();
    for (const page of [alice, bob]) await page.locator('.perspective-card').first().waitFor();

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
        const layer = from.parentNode.querySelector('[aria-hidden=true]');
        for (let i = 0; i < 100; i++)
            pokerEffects.throwEmoji(layer, from.dataset.seat, to.dataset.seat, '⚾');
        return layer.childElementCount;
    });
    assert.equal(peak, 12);
    await bob.waitForFunction(() => !document.querySelector('.emoji-projectile'));
    assert.equal(await bob.evaluate(() => window.audioContexts), 1);

    await bob.evaluate(() => {
        const layer = document.querySelector('[data-seat]').parentNode.querySelector('[aria-hidden=true]');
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
    await alice.close();
    await bob.locator('button:has-text("New Round")').click();
    await bob.locator('.perspective-card').first().waitFor();
    assert.deepEqual(errors, []);
}

const browsers = (process.env.BROWSERS ?? 'chromium,firefox,webkit').split(',');
for (const name of browsers.map(value => value.trim())) {
    if (!Object.hasOwn(launchers, name)) throw new Error('Unknown browser ' + name);
    test(`${name} - rapid throws, JS failure, recovery, vote and moderator change`,
        t => playGame(t, launchers[name]));
}
