// The Books page's comic reader: Previous, Next, the page dropdown, the arrow keys and a click on either half of the
// page swap the page shown, and put it in the address, so it can be linked and reloaded. Right to left (manga), the
// left side moves forward. Fit is remembered by the browser. Without this script the controls are a form and links.
(function () {
    const form = document.querySelector('[data-comic-reader]');
    const image = document.getElementById('comic-page');
    const frame = document.getElementById('comic-page-frame');
    if (!form || !image || !frame) {
        return;
    }

    const pages = JSON.parse(form.dataset.pages || '[]');
    const rightToLeft = form.dataset.rtl === 'true';
    const choice = form.querySelector('select[name="p"]');
    const steps = form.querySelectorAll('[data-comic-step]');
    const fit = form.querySelector('[data-comic-fit]');
    const fitKey = 'fetchshelf.comic-fit';
    form.querySelector('[data-comic-go]')?.remove();
    document.getElementById('comic-fit-choice')?.removeAttribute('hidden');

    function current() {
        return Number(choice.value);
    }

    function address(page) {
        const url = new URL(window.location.href);
        url.searchParams.set('p', String(page));
        return url.pathname + url.search;
    }

    function setLink(link, page) {
        if (page >= 1 && page <= pages.length) {
            link.href = address(page);
            link.removeAttribute('aria-disabled');
        } else {
            link.removeAttribute('href');
            link.setAttribute('aria-disabled', 'true');
        }
    }

    function show(page) {
        if (page < 1 || page > pages.length) {
            return;
        }

        choice.value = String(page);
        image.src = pages[page - 1];
        image.alt = 'Page ' + page + ' of ' + pages.length;
        history.replaceState(null, '', address(page));
        for (const link of steps) {
            setLink(link, page + Number(link.dataset.comicStep));
        }

        if (frame.getBoundingClientRect().top < 0) {
            frame.scrollIntoView();
        }

        // The next page is fetched ahead, so it shows at once.
        if (page < pages.length) {
            new Image().src = pages[page];
        }
    }

    // A move to the left or the right, as the reader sees the page: forward is to the right, unless right to left.
    function move(toLeft) {
        show(current() + (toLeft === rightToLeft ? 1 : -1));
    }

    choice.addEventListener('change', function () {
        show(current());
    });

    for (const link of steps) {
        link.addEventListener('click', function (event) {
            event.preventDefault();
            show(current() + Number(link.dataset.comicStep));
        });
    }

    image.addEventListener('click', function (event) {
        const box = image.getBoundingClientRect();
        move(event.clientX - box.left < box.width / 2);
    });

    document.addEventListener('keydown', function (event) {
        const target = event.target;
        if (event.ctrlKey || event.metaKey || event.altKey || event.shiftKey
            || (target instanceof Element && ['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName))) {
            return;
        }

        if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') {
            event.preventDefault();
            move(event.key === 'ArrowLeft');
        }
    });

    function applyFit(value) {
        frame.classList.remove('fit-width', 'fit-height', 'fit-original');
        frame.classList.add('fit-' + value);
    }

    let saved = null;
    try {
        saved = window.localStorage.getItem(fitKey);
    } catch {
        // No storage, such as in a private window: the fit isn't remembered.
    }

    if (saved && [...fit.options].some(function (option) { return option.value === saved; })) {
        fit.value = saved;
    }

    applyFit(fit.value);
    fit.addEventListener('change', function () {
        applyFit(fit.value);
        try {
            window.localStorage.setItem(fitKey, fit.value);
        } catch {
            // As above.
        }
    });

    if (current() < pages.length) {
        new Image().src = pages[current()];
    }
})();
