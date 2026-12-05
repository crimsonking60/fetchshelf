// The Books page's player (a book's page, or its dialog on the Books page): the browser's own <audio>, which this plays
// one file after the other through the book's Play buttons, Previous and Next, at the speed chosen (kept in the
// browser), and with the book on a phone's lock screen. Listeners are on the document, so a book opened in the dialog
// later works as well; media events don't bubble, so they are caught on the way down. Without a script the player
// still plays the first file.
(function () {
    const speedKey = 'fetchshelf-player-speed';

    function playerOf(element) {
        return element.closest('[data-book-player]');
    }

    // The Play buttons of the player's book: in the same page or dialog as the player.
    function tracksOf(player) {
        return Array.from(player.parentElement.querySelectorAll('[data-player-track]'));
    }

    function currentIndex(player) {
        return Number(player.dataset.track || '0');
    }

    function storedSpeed() {
        try {
            return Number(localStorage.getItem(speedKey)) || 1;
        } catch {
            return 1;
        }
    }

    function applySpeed(audio, speed) {
        audio.defaultPlaybackRate = speed;
        audio.playbackRate = speed;
    }

    function play(player, index) {
        const tracks = tracksOf(player);
        const track = tracks[index];
        if (!track) {
            return;
        }
        const audio = player.querySelector('audio');
        player.dataset.track = String(index);
        audio.src = track.dataset.src;
        applySpeed(audio, storedSpeed());
        tracks.forEach(function (other, i) {
            other.closest('li').classList.toggle('playing', i === index);
        });
        const now = player.querySelector('[data-player-now]');
        if (now) {
            now.textContent = 'File ' + (index + 1) + ' of ' + tracks.length + ': ' + track.dataset.name;
        }
        audio.play().catch(function () { /* the browser refused to start without a click: the controls are there */ });
    }

    function step(player, by) {
        const index = currentIndex(player) + by;
        if (index >= 0 && index < tracksOf(player).length) {
            play(player, index);
        }
    }

    function showOnLockScreen(player) {
        if (!('mediaSession' in navigator)) {
            return;
        }
        const tracks = tracksOf(player);
        const track = tracks[currentIndex(player)];
        navigator.mediaSession.metadata = new MediaMetadata({
            title: player.dataset.title || '',
            artist: player.dataset.artist || '',
            album: track ? track.dataset.name : '',
            artwork: player.dataset.cover ? [{ src: player.dataset.cover }] : [],
        });
        const audio = player.querySelector('audio');
        const handlers = {
            previoustrack: tracks.length > 1 ? function () { step(player, -1); } : null,
            nexttrack: tracks.length > 1 ? function () { step(player, 1); } : null,
            seekbackward: function () { audio.currentTime = Math.max(0, audio.currentTime - 15); },
            seekforward: function () { audio.currentTime = audio.currentTime + 30; },
        };
        Object.keys(handlers).forEach(function (action) {
            try {
                navigator.mediaSession.setActionHandler(action, handlers[action]);
            } catch {
                // An action this browser doesn't know.
            }
        });
    }

    document.addEventListener('click', function (event) {
        const target = event.target instanceof Element ? event.target : null;
        const track = target ? target.closest('[data-player-track]') : null;
        if (track) {
            const player = track.closest('ul').parentElement.querySelector('[data-book-player]');
            if (player) {
                play(player, Number(track.dataset.playerTrack));
            }
            return;
        }
        const stepper = target ? target.closest('[data-player-step]') : null;
        if (stepper && playerOf(stepper)) {
            step(playerOf(stepper), Number(stepper.dataset.playerStep));
        }
    });

    document.addEventListener('change', function (event) {
        const select = event.target instanceof Element ? event.target.closest('[data-player-speed]') : null;
        if (!select || !playerOf(select)) {
            return;
        }
        const speed = Number(select.value) || 1;
        try {
            localStorage.setItem(speedKey, String(speed));
        } catch {
            // Not kept: it still applies to this book.
        }
        applySpeed(playerOf(select).querySelector('audio'), speed);
    });

    // The speed kept in the browser, set on a player as it starts.
    document.addEventListener('play', function (event) {
        const player = event.target instanceof HTMLAudioElement ? playerOf(event.target) : null;
        if (!player) {
            return;
        }
        const speed = storedSpeed();
        if (event.target.playbackRate !== speed) {
            applySpeed(event.target, speed);
        }
        const select = player.querySelector('[data-player-speed]');
        if (select && Array.from(select.options).some(function (o) { return Number(o.value) === speed; })) {
            select.value = String(speed);
        }
        if (tracksOf(player).length > 0 && !player.dataset.track) {
            player.dataset.track = '0';
            tracksOf(player)[0].closest('li').classList.add('playing');
        }
        showOnLockScreen(player);
    }, true);

    document.addEventListener('ended', function (event) {
        const player = event.target instanceof HTMLAudioElement ? playerOf(event.target) : null;
        if (player) {
            step(player, 1);
        }
    }, true);

    // Closing the Books page's dialog stops its player; opening another book replaces it, which stops it too.
    document.addEventListener('close', function (event) {
        if (event.target instanceof HTMLDialogElement) {
            event.target.querySelectorAll('[data-book-player] audio').forEach(function (audio) { audio.pause(); });
        }
    }, true);
})();
