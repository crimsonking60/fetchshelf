// The Books page's epub reader: Previous, Next, the chapter dropdown and the arrow keys swap the chapter in its frame,
// and put the chapter in the address, so it can be linked and reloaded. Without this script they are a form and links.
(function () {
    const form = document.querySelector('[data-epub-reader]');
    const frame = document.getElementById('epub-chapter');
    if (!form || !frame) {
        return;
    }

    const chapters = JSON.parse(form.dataset.chapters || '[]');
    const choice = form.querySelector('select[name="chapter"]');
    const previous = form.querySelector('[data-epub-step="-1"]');
    const next = form.querySelector('[data-epub-step="1"]');
    form.querySelector('[data-epub-go]')?.remove();

    function current() {
        return Number(choice.value);
    }

    function setLink(link, chapter) {
        const url = new URL(window.location.href);
        url.searchParams.set('chapter', String(chapter));
        if (chapter >= 1 && chapter <= chapters.length) {
            link.href = url.pathname + url.search;
            link.removeAttribute('aria-disabled');
        } else {
            link.removeAttribute('href');
            link.setAttribute('aria-disabled', 'true');
        }
    }

    function show(chapter) {
        if (chapter < 1 || chapter > chapters.length) {
            return;
        }

        choice.value = String(chapter);
        frame.src = chapters[chapter - 1];
        frame.title = choice.options[choice.selectedIndex].text.replace(/^\d+\.\s*/, '');
        const url = new URL(window.location.href);
        url.searchParams.set('chapter', String(chapter));
        history.replaceState(null, '', url.pathname + url.search);
        setLink(previous, chapter - 1);
        setLink(next, chapter + 1);
    }

    choice.addEventListener('change', function () {
        show(current());
    });

    for (const link of [previous, next]) {
        link.addEventListener('click', function (event) {
            event.preventDefault();
            show(current() + Number(link.dataset.epubStep));
        });
    }

    function onKey(event) {
        const target = event.target;
        if (event.ctrlKey || event.metaKey || event.altKey || event.shiftKey
            || (target instanceof Element && ['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName))) {
            return;
        }

        if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') {
            event.preventDefault();
            show(current() + (event.key === 'ArrowLeft' ? -1 : 1));
        }
    }

    document.addEventListener('keydown', onKey);
    // The chapter runs no scripts of its own, but the keys pressed while it has the focus reach this page through it.
    frame.addEventListener('load', function () {
        try {
            frame.contentDocument?.addEventListener('keydown', onKey);
        } catch {
            // Not reachable, such as an error page: the keys work once the focus is back on this page.
        }
    });
})();
