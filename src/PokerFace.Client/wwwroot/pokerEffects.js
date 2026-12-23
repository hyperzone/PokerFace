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

    function throwEmoji(layer, sender, target, emoji, soundEnabled = true) {
        if (!layer?.isConnected || layer.childElementCount >= maxProjectiles) return;
        const table = layer.parentElement;
        const from = table.querySelector(`[data-seat="${sender}"]`);
        const to = table.querySelector(`[data-seat="${target}"]`);
        if (!to) return;

        // Only this empty layer is owned by JS. Observers throw from the centre.
        const item = document.createElement('span');
        item.className = 'emoji-projectile';
        item.textContent = emoji;
        const bounds = layer.getBoundingClientRect();
        function position(point, seat) {
            const rect = (seat.querySelector('.mascot') ?? seat).getBoundingClientRect();
            item.style.setProperty('--' + point + '-x', (rect.left - bounds.left + rect.width / 2) + 'px');
            item.style.setProperty('--' + point + '-y', (rect.top - bounds.top + rect.height / 2) + 'px');
        }
        position('start', from ?? layer);
        position('end', to);
        const timeout = setTimeout(remove, 1200);
        function remove() {
            clearTimeout(timeout);
            item.remove();
        }
        item.addEventListener('animationend', () => {
            remove();
            const face = to.querySelector('.mascot');
            if (!face?.isConnected || table.closest('.still') || matchMedia('(prefers-reduced-motion: reduce)').matches) return;
            face.getAnimations().find(animation => animation.id === 'impact')?.cancel();
            const backgroundImage = getComputedStyle(face).getPropertyValue('--impact');
            face.animate([8, -6, 4, 0].map(angle => ({ backgroundImage, transform: `rotate(${angle}deg)` })),
                { id: 'impact', duration: 950 });
        }, { once: true });
        item.addEventListener('animationcancel', remove, { once: true });
        layer.appendChild(item);

        if (!soundEnabled) return;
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
