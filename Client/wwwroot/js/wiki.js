(() => {
    const article = document.getElementById('main-outlet');
    if (article) {
        window.enablePageImageViewer?.(article);
        window.detectYouTubeVideos?.(article);
        window.enableAllCookieForms?.();
        if (window.katex)
            window.renderMath?.(article);

        enableTableFullscreen(article);
    }

    function enableTableFullscreen(content) {
        const fullscreenSupported = document.fullscreenEnabled && !!Element.prototype.requestFullscreen;
        const buttons = new Map();

        function isFullscreen(wrapper) {
            return document.fullscreenElement === wrapper || wrapper.classList.contains('wiki-table-fullscreen');
        }

        function updateButton(wrapper) {
            const button = buttons.get(wrapper);
            const active = isFullscreen(wrapper);
            button.textContent = active ? 'Exit fullscreen' : 'Fullscreen';
            button.setAttribute('aria-pressed', active ? 'true' : 'false');
        }

        // Used when the browser doesn't support element fullscreen, the table then covers the window instead
        function setFallbackFullscreen(wrapper, active) {
            wrapper.classList.toggle('wiki-table-fullscreen', active);
            document.body.classList.toggle('wiki-table-fullscreen-open', active);
            updateButton(wrapper);
            buttons.get(wrapper).focus();
        }

        for (const wrapper of content.querySelectorAll('.wiki-table')) {
            const scroll = wrapper.querySelector('.wiki-table-scroll');

            // Small tables that fit fine don't need the extra button
            if (!scroll || (!wrapper.classList.contains('wiki-table-wide') && scroll.scrollWidth <= scroll.clientWidth))
                continue;

            const toolbar = document.createElement('div');
            toolbar.className = 'wiki-table-toolbar';
            const button = document.createElement('button');
            button.type = 'button';
            button.className = 'wiki-table-toggle';
            toolbar.append(button);
            wrapper.prepend(toolbar);
            buttons.set(wrapper, button);
            updateButton(wrapper);

            button.addEventListener('click', async () => {
                if (!fullscreenSupported) {
                    setFallbackFullscreen(wrapper, !isFullscreen(wrapper));
                    return;
                }

                try {
                    if (document.fullscreenElement === wrapper) {
                        await document.exitFullscreen();
                    } else {
                        await wrapper.requestFullscreen();
                    }
                } catch {
                    setFallbackFullscreen(wrapper, !isFullscreen(wrapper));
                }
            });

            wrapper.addEventListener('keydown', event => {
                if (event.key === 'Escape' && wrapper.classList.contains('wiki-table-fullscreen')) {
                    setFallbackFullscreen(wrapper, false);
                    event.preventDefault();
                }
            });
        }

        if (buttons.size > 0) {
            document.addEventListener('fullscreenchange', () => {
                for (const wrapper of buttons.keys())
                    updateButton(wrapper);
            });
        }
    }

    const menuToggle = document.querySelector('.wiki-menu-toggle');
    const sidebar = document.getElementById('wiki-sidebar');
    if (menuToggle && sidebar) {
        function setMenuOpen(open) {
            document.body.classList.toggle('wiki-menu-open', open);
            menuToggle.setAttribute('aria-expanded', open ? 'true' : 'false');
        }

        // Animations are only enabled after the page is set up so that the initial state isn't animated
        requestAnimationFrame(() => requestAnimationFrame(() => document.body.classList.add('wiki-menu-animate')));

        menuToggle.addEventListener('click', () => {
            const open = !document.body.classList.contains('wiki-menu-open');
            setMenuOpen(open);
            if (open) {
                window.scrollTo({ top: 0 });
                sidebar.querySelector('input, a')?.focus();
            }
        });

        sidebar.addEventListener('keydown', event => {
            if (event.key === 'Escape' && document.body.classList.contains('wiki-menu-open') &&
                getComputedStyle(menuToggle).display !== 'none') {
                setMenuOpen(false);
                menuToggle.focus();
            }
        });
    }

    const form = document.querySelector('.wiki-search');
    if (!form)
        return;

    const input = form.querySelector('input');
    const list = document.getElementById('wiki-suggestions');
    let timer;
    let request;

    function closeSuggestions() {
        clearTimeout(timer);
        request?.abort();
        list.replaceChildren();
        list.hidden = true;
    }

    input.addEventListener('input', () => {
        closeSuggestions();
        const query = input.value.trim();
        if (query.length < 2)
            return;

        timer = setTimeout(async () => {
            request = new AbortController();
            const { signal } = request;
            try {
                const url = new URL(form.dataset.suggestions);
                url.searchParams.set('q', query);
                const response = await fetch(url, { signal, headers: { Accept: 'application/json' } });
                if (!response.ok)
                    return;
                const results = await response.json();
                if (signal.aborted)
                    return;

                for (const result of results) {
                    const row = document.createElement('li');
                    const link = document.createElement('a');
                    link.href = result.url;
                    link.textContent = result.title;
                    if (result.snippet) {
                        const snippet = document.createElement('span');
                        snippet.textContent = result.snippet;
                        link.append(snippet);
                    }
                    row.append(link);
                    list.append(row);
                }
                list.hidden = results.length === 0;
            } catch {
                // The regular search form remains available if suggestions fail or the request was superseded.
            }
        }, 220);
    });

    form.addEventListener('keydown', event => {
        if (event.key === 'Escape' && !list.hidden) {
            closeSuggestions();
            input.focus();
            event.preventDefault();
        } else if ((event.key === 'ArrowDown' || event.key === 'ArrowUp') && !list.hidden) {
            const links = Array.from(list.querySelectorAll('a'));
            const current = links.indexOf(document.activeElement);
            const next = event.key === 'ArrowDown' ? Math.min(current + 1, links.length - 1) : current - 1;
            (links[next] || input).focus();
            event.preventDefault();
        }
    });

    form.addEventListener('focusout', event => {
        if (!form.contains(event.relatedTarget))
            closeSuggestions();
    });
})();
