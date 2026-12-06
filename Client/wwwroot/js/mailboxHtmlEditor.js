// noinspection JSDeprecatedSymbols
// Simple WYSIWYG editor for HTML emails. The content is edited inside an iframe that is sandboxed without
// scripts (but same origin so that this module can access it), so quoted email content can't run code and its
// styles can't affect the page. The content security policy also blocks loading anything except images.
//
// Formatting is done with document.execCommand even though it is marked as deprecated: it is the only browser API
// that edits rich text while keeping the native undo / redo history working, and there is no replacement for it
// yet. All browsers still support it, and every call checks the result so that an unsupported command is reported
// instead of silently doing nothing.
const shell = `<!doctype html><html lang="en"><head><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy"
      content="default-src 'none'; img-src https: data:; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
<meta name="referrer" content="no-referrer">
<style>
    html { height: 100%; }
    body { box-sizing: border-box; min-height: 100%; margin: 0; padding: 0.75rem; color: #212529; background: #fff;
           font: 1rem/1.45 system-ui, sans-serif; overflow-wrap: anywhere; }
    body:focus { outline: none; }
    img { max-width: 100%; height: auto; }
    pre { white-space: pre-wrap; }
    table { max-width: 100%; }
</style>
</head><body></body></html>`;

const allowedCommands = new Set([
    'bold', 'italic', 'underline', 'strikeThrough', 'insertUnorderedList', 'insertOrderedList', 'removeFormat',
    'unlink', 'undo', 'redo',
]);

const blockFormats = new Set(['p', 'h2', 'h3', 'blockquote', 'pre']);

export function create(frame, receiver, value) {
    return new Promise((resolve, reject) => {
        frame.addEventListener('load', () => {
            try {
                resolve(setup(frame, receiver, value));
            } catch (e) {
                reject(e);
            }
        }, { once: true });
        frame.srcdoc = shell;
    });
}

function setup(frame, receiver, value) {
    const doc = frame.contentDocument;
    let timer = null;
    let disposed = false;
    let edited = false;

    doc.body.innerHTML = value ?? '';
    doc.designMode = 'on';

    // Produce tags like <b> rather than spans with inline styles, and paragraphs for new lines
    doc.execCommand('styleWithCSS', false, false);
    doc.execCommand('defaultParagraphSeparator', false, 'div');

    function notify() {
        if (disposed) return;
        clearTimeout(timer);
        timer = null;
        receiver.invokeMethodAsync('EditorChanged', doc.body.innerHTML);
    }

    function scheduleNotify() {
        // The first edit is reported right away (unlike the content) so that a warning about losing changes can
        // be shown even if a button is pressed immediately after typing
        if (!edited && !disposed) {
            edited = true;
            receiver.invokeMethodAsync('EditorEdited');
        }

        clearTimeout(timer);
        timer = setTimeout(notify, 300);
    }

    doc.addEventListener('input', scheduleNotify);

    return {
        getHtml() {
            clearTimeout(timer);
            timer = null;
            return doc.body.innerHTML;
        },
        setHtml(html) {
            doc.body.innerHTML = html ?? '';
        },
        getText() {
            return normalize(toText(doc.body)).replaceAll(preservedSpace, ' ');
        },
        focusStart() {
            frame.scrollIntoView({ block: 'nearest', inline: 'nearest' });
            frame.contentWindow.focus();
            const selection = doc.getSelection();
            selection.removeAllRanges();
            const range = doc.createRange();
            range.setStart(doc.body, 0);
            range.collapse(true);
            selection.addRange(range);
        },
        // These return false when the browser could not apply the formatting
        command(name) {
            if (!allowedCommands.has(name)) return false;
            frame.contentWindow.focus();
            const applied = doc.execCommand(name, false, null);
            scheduleNotify();
            return applied;
        },
        formatBlock(tag) {
            if (!blockFormats.has(tag)) return false;
            frame.contentWindow.focus();
            const applied = doc.execCommand('formatBlock', false, tag);
            scheduleNotify();
            return applied;
        },
        createLink() {
            const selection = doc.getSelection();
            if (!selection || selection.rangeCount < 1) return true;
            const range = selection.getRangeAt(0);

            const input = window.prompt('Link address (https://...)', 'https://');
            if (!input) return true;

            let url;
            try {
                url = new URL(input.trim());
            } catch {
                window.alert('That is not a valid link address.');
                return true;
            }

            if (url.protocol !== 'https:' && url.protocol !== 'http:' && url.protocol !== 'mailto:') {
                window.alert('Only http, https, and mailto links are allowed.');
                return true;
            }

            frame.contentWindow.focus();
            selection.removeAllRanges();
            selection.addRange(range);

            let applied;
            if (range.collapsed) {
                // Without a selection insert the address itself as the link text (inserted as HTML through
                // execCommand rather than DOM changes so that it can be undone)
                const link = doc.createElement('a');
                link.href = url.href;
                link.textContent = url.href;
                applied = doc.execCommand('insertHTML', false, link.outerHTML);
            } else {
                applied = doc.execCommand('createLink', false, url.href);
            }

            scheduleNotify();
            return applied;
        },
        dispose() {
            disposed = true;
            clearTimeout(timer);
            doc.removeEventListener('input', scheduleNotify);
        },
    };
}

const blockTags = new Set([
    'ADDRESS', 'ARTICLE', 'ASIDE', 'CAPTION', 'DD', 'DIV', 'DL', 'DT', 'FIGCAPTION', 'FIGURE', 'FOOTER', 'HEADER',
    'MAIN', 'NAV', 'OL', 'SECTION', 'TABLE', 'TBODY', 'TFOOT', 'THEAD', 'TR', 'UL',
]);

const paragraphTags = new Set(['P', 'H1', 'H2', 'H3', 'H4', 'H5', 'H6']);

// Private use characters that are only converted to line breaks once all the text is known so that adjacent
// blocks don't create extra empty lines
const preservedSpace = '\uE000';
const blockBreak = '\uE001';
const paragraphBreak = '\uE002';

// Converts the edited content to plain text with quotes marked with ">" like plain text emails do. This matches
// MailboxHtml.ToPlainText on the server, which creates the plain text alternative of sent HTML emails. listNumber is
// the number of the item in a numbered list (0 otherwise), which is counted while going through the list as looking
// up the position of each item separately would take quadratic time.
function toText(node, listNumber = 0) {
    if (node.nodeType === Node.TEXT_NODE) return node.data.replace(/\s+/g, ' ');
    if (node.nodeType !== Node.ELEMENT_NODE) return '';

    switch (node.tagName) {
        case 'BR':
            return '\n';
        case 'HR':
            return `${blockBreak}----${blockBreak}`;
        case 'IMG':
            return node.getAttribute('alt') ?? '';
        case 'PRE':
            return blockBreak + node.textContent.replaceAll(' ', preservedSpace) + blockBreak;
        case 'HEAD':
        case 'NOSCRIPT':
        case 'SCRIPT':
        case 'STYLE':
        case 'TEMPLATE':
        case 'TITLE':
            return '';
    }

    let itemNumber = 0;
    const content = Array.from(node.childNodes, child =>
        toText(child, node.tagName === 'OL' && child.tagName === 'LI' ? ++itemNumber : 0)).join('');

    switch (node.tagName) {
        case 'BLOCKQUOTE':
            return blockBreak + normalize(content).split('\n').map(line => line.length === 0 ? '>' :
                line.startsWith('>') ? '>' + line : '> ' + line).join('\n') + blockBreak;
        case 'LI': {
            const marker = listNumber > 0 ? `${listNumber}. ` : '- ';
            return blockBreak + marker + content.replace(/^[ \uE001\uE002]+|[ \uE001\uE002]+$/g, '') + blockBreak;
        }
        case 'A': {
            const href = node.getAttribute('href');
            const text = content.trim();
            return href && text !== href && /^https?:/i.test(href) ? `${content} <${href}>` : content;
        }
        case 'TD':
        case 'TH':
            return content + ' ';
    }

    if (paragraphTags.has(node.tagName)) return paragraphBreak + content + paragraphBreak;
    return blockTags.has(node.tagName) ? blockBreak + content + blockBreak : content;
}

function normalize(text) {
    text = text.replace(/[ \t]*[\uE001\uE002][ \t\uE001\uE002]*/g, (match, offset, whole) => {
        // A block that ends with an explicit line break doesn't start a new line again (same as how browsers
        // show trailing line breaks)
        const previous = offset > 0 ? whole[offset - 1] : '\n';
        const paragraph = match.includes(paragraphBreak);

        if (previous !== '\n') return paragraph ? '\n\n' : '\n';
        if (!paragraph) return '';
        return offset > 1 && whole[offset - 2] !== '\n' ? '\n' : '';
    });

    return text.replace(/[ \t]*\n[ \t]*/g, '\n').replace(/\n{3,}/g, '\n\n').replace(/^[ \n]+|[ \n]+$/g, '');
}
