window.pokerEffects = (() => {
    const maxProjectiles = 12;
    let context;
    let nextWhoosh = 0;

    // Some browsers suspend Web Audio until the user interacts with the page.
    // Avoid accumulating scheduled notes or resume promises while suspended.
    function enableAudio() {
        if (context?.state === 'suspended') context.resume().catch(() => {});
    }
    document.addEventListener('pointerdown', enableAudio);
    document.addEventListener('keydown', enableAudio);

    function play(effect) {
        try {
            context ??= new (window.AudioContext || window.webkitAudioContext)();
            if (context.state === 'running') effect(context);
        } catch {
            // Audio is optional, including on devices without an audio output.
        }
    }

    function note(ctx, type, frequency, start, duration, volume, attack) {
        const osc = ctx.createOscillator();
        const gain = ctx.createGain();
        osc.type = type;
        osc.frequency.setValueAtTime(frequency, start);
        gain.gain.setValueAtTime(0, start);
        gain.gain.linearRampToValueAtTime(volume, start + attack);
        if (type === 'sawtooth') {
            const filter = ctx.createBiquadFilter();
            filter.type = 'lowpass';
            filter.frequency.setValueAtTime(200, start);
            filter.frequency.exponentialRampToValueAtTime(2000, start + 0.1);
            osc.connect(filter);
            filter.connect(gain);
            gain.gain.linearRampToValueAtTime(0, start + duration);
        } else {
            if (type === 'triangle') osc.frequency.exponentialRampToValueAtTime(100, start + 0.7);
            osc.connect(gain);
            gain.gain.exponentialRampToValueAtTime(0.0001, start + duration);
        }
        gain.connect(ctx.destination);
        osc.onended = () => {
            osc.disconnect();
            gain.disconnect();
        };
        osc.start(start);
        osc.stop(start + duration);
    }

    function throwEmoji(layer, sender, target, emoji) {
        if (!layer?.isConnected || layer.childElementCount >= maxProjectiles) return;
        const table = layer.parentElement;
        const from = table.querySelector(`[data-seat="${sender}"]`);
        const to = table.querySelector(`[data-seat="${target}"]`);
        if (!to) return;

        // Only this empty layer is owned by JS. Observers throw from the centre.
        const item = document.createElement('span');
        item.className = 'emoji-projectile';
        item.textContent = emoji;
        item.style.setProperty('--start-x', from?.style.left || '50%');
        item.style.setProperty('--start-y', from?.style.top || '50%');
        item.style.setProperty('--end-x', to.style.left);
        item.style.setProperty('--end-y', to.style.top);
        const timeout = setTimeout(remove, 1200);
        function remove() {
            clearTimeout(timeout);
            item.remove();
        }
        item.addEventListener('animationend', remove, { once: true });
        item.addEventListener('animationcancel', remove, { once: true });
        layer.appendChild(item);

        play(ctx => {
            if (ctx.currentTime < nextWhoosh) return;
            nextWhoosh = ctx.currentTime + 0.125;
            note(ctx, 'triangle', 800, ctx.currentTime, 0.8, 0.05, 0.1);
        });
    }

    return {
        throwEmoji,
        playDing: () => play(ctx => note(ctx, 'sine', 987.77, ctx.currentTime, 0.8, 0.1, 0.01)),
        playTrumpet: () => play(ctx => {
            note(ctx, 'sawtooth', 392, ctx.currentTime, 0.2, 0.1, 0.05);
            note(ctx, 'sawtooth', 392, ctx.currentTime + 0.25, 0.3, 0.1, 0.05);
            note(ctx, 'sawtooth', 523.25, ctx.currentTime + 0.6, 0.8, 0.1, 0.05);
        })
    };
})();
