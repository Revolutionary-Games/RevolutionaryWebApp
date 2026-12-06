// Interop methods for RevolutionaryWebApp
"use strict";

// Hack to pass around proper File objects with the logic in C#
const fileObjects = {};

function addToHistory(uri) {
    // Skip if not supported
    if (!history) {
        console.log("History is not supported on this browser");
        return;
    }

    history.pushState(null, "", uri);
}

function getCurrentURL() {
    return window.location.href;
}

function getPreferredLanguages() {
    return navigator.languages?.length ? Array.from(navigator.languages) : [navigator.language];
}

function getCSRFToken() {
    return document.getElementById("csrfUserToken").value;
}

function getCSRFTokenExpiry() {
    return document.getElementById("csrfTokenExpiryTimestamp").value;
}

function getSiteConfig() {
    return document.getElementById("siteConfig").value;
}

function getStaticHomePageNotice() {
    const element = document.getElementById("homePageNoticeTextSource");

    if (!element)
        return null;

    return element.value;
}

function registerPageUnloadCallback(notifyObject) {
    window.onbeforeunload = function () {
        return notifyObject.invokeMethod("onBeforeUnload");
    }
}

function scrollToElement(id, smooth, block) {
    const element = document.getElementById(id);

    if (element instanceof HTMLElement) {
        element.scrollIntoView({
            behavior: smooth ? "smooth" : "auto",
            block: block ?? "center",
            inline: "nearest"
        });
    }
}

function getSelection(element) {
    return [element.selectionStart, element.selectionEnd];
}

// When scroll is true the element is scrolled into view if it is not already visible
function setCaretAndFocus(element, caret, scroll){
    element.setSelectionRange(caret, caret);
    element.focus({preventScroll: !scroll});
}

// Render latex math in element children
function renderMath(element) {
    const targets = element.getElementsByClassName("math");
    for (const el of targets) {
        let block = false;
        let text = el.textContent;

        // Need to do a bit of processing here to convert to katex working format from Markdig
        if (text.startsWith("\\(")) {
            text = text.substring(2, text.length - 2);
        } else {
            let start = text.indexOf("\\[");
            if (start !== -1) {
                start += 2;
                let end = text.lastIndexOf("\\]");
                if (end === -1)
                    end = text.length - 2;
                text = text.substring(start, end);
                block = true;
            }
        }

        katex.render(text, el, {
            throwOnError: false,
            displayMode: block,
        });
    }
}

// Helper for getting dropped files into C# by going through an InputFile
// This workaround is needed until this feature is done: https://github.com/dotnet/aspnetcore/issues/18754
function registerFileDropArea(dropElement, inputElementId) {
    // Looks like there's no way to reliably check this from C# so this check is here
    if (!dropElement)
        return;

    // Skip duplicate listeners
    if (dropElement.dataset.dropListen === inputElementId)
        return;

    dropElement.addEventListener("drop", (event) => {
        event.preventDefault();

        const inputElement = document.getElementById(inputElementId);
        if (!inputElement || inputElement.disabled)
            return;

        inputElement.files = event.dataTransfer.files;

        // Need to trigger an event to make the C# code notice this
        const changeEvent = new Event('change');
        inputElement.dispatchEvent(changeEvent);

    }, false);

    dropElement.dataset.dropListen = inputElementId;
}

// Firefox only starts dragging an element when the drag carries some data, which Blazor can't set. This makes
// draggable elements inside the container carry data. A custom type is used so that dropping on text inputs or other
// pages doesn't insert anything.
// Blazor's own drag end handler doesn't run if the dragged element is removed during the drag, so when dotNetHelper is
// given, dragEndMethod is called on it when the drag ends instead.
function registerDragDataSource(container, dataType, dotNetHelper, dragEndMethod) {
    if (!container)
        return;

    // Skip duplicate listeners
    if (container.dataset.dragSource === dataType)
        return;

    container.addEventListener("dragstart", (event) => {
        if (!(event.target instanceof Element))
            return;

        const source = event.target.closest('[draggable="true"]');
        if (!source)
            return;

        event.dataTransfer.setData(dataType, "move");
        event.dataTransfer.effectAllowed = "move";

        // A listener on the element itself is still called after the element is detached
        if (dotNetHelper) {
            source.addEventListener("dragend", () => {
                // The component may have been disposed during the drag
                dotNetHelper.invokeMethodAsync(dragEndMethod).catch(() => {});
            }, { once: true });
        }
    });

    container.dataset.dragSource = dataType;
}

// Hack needed for putFormFile (and chunked variant) to work
function storeFileInputFilesForLaterUse(inputElementId) {
    const inputElement = document.getElementById(inputElementId);

    for (const file of inputElement.files)
        fileObjects[file.name] = file;
}

// C# can't properly stream file bodies, so this helper is used to put form files
function putFormFile(fileName, url) {
    const file = fileObjects[fileName];

    if (!file) {
        return new Promise((resolve, reject) => {
            reject("Form file object not found");
        });
    }

    delete fileObjects[fileName];

    return performPut(url, file.type, file);
}

// This variant allows sending a part of the file to an url (used for multipart uploads).
// Call reportFormFileChunksUploaded after uploading all parts.
function putFormFileChunk(fileName, url, offset, length) {
    const file = fileObjects[fileName];

    if (!file) {
        return new Promise((resolve, reject) => {
            reject("Form file object not found");
        });
    }

    console.log("Starting chunk upload " + fileName + " offset: " + offset + " length: " + length);
    const chunkEnd = offset + length;

    /* "Content-Range": "bytes " + offset + "-" + (chunkEnd - 1) + "/" + file.size, */
    return performPut(url, file.type, file.slice(offset, chunkEnd));
}

function reportFormFileChunksUploaded(fileName) {
    delete fileObjects[fileName];
}

function performPut(url, type, body) {
    return new Promise((resolve, _) => {
        window.fetch(url, {
            method: 'PUT',
            headers: {
                "Content-Type": type ?? "application/octet-stream"
            },
            body: body
        }).then(response => {
            if (!response.ok) {
                response.text().then(text => {
                    resolve("Invalid response from server (" + response.status + "): " + text);
                }).catch(_ => {
                    resolve("Invalid response from server (" + response.status + "): (failed to read body)");
                });
            } else {
                resolve();
            }
        }).catch(error => {
            let extra = "";
            if (error.response) {
                extra = " server responded with (" + error.response.status + ")";
            }

            resolve("Fetch error: " + error + extra);
        });
    });
}

function openMailboxLink(destination) {
    const url = new URL(destination);
    if ((url.protocol !== "https:" && url.protocol !== "http:") || url.username || url.password) {
        throw new Error("This email link is not a valid web destination.");
    }

    window.open(url.href, "_blank", "noopener,noreferrer");
}

// The following function is copied from:
// https://www.meziantou.net/generating-and-downloading-a-file-in-a-blazor-webassembly-application.htm
function downloadFileFromBytes(filename, contentType, content) {
    // Create the URL
    const file = new File([content], filename, {type: contentType});
    const exportUrl = URL.createObjectURL(file);

    // Create the <a> element and click on it
    const a = document.createElement("a");
    document.body.appendChild(a);
    a.href = exportUrl;
    a.download = filename;
    a.target = "_self";
    a.click();

    // We don't need to keep the object url, let's release the memory
    // On Safari it seems you need to comment this line... (please let me know if you know why)
    URL.revokeObjectURL(exportUrl);
}

function appendLogLines(containerId, lastLineNewText, newLinesHtml) {
    const container = document.getElementById(containerId);
    if (!container)
        return;

    const scrollContainer = container.closest('.output-content');
    let wasAtBottom = false;
    if (scrollContainer) {
        // Check if we were scrolled to the bottom (with some tolerance)
        wasAtBottom = Math.abs(scrollContainer.scrollHeight - scrollContainer.scrollTop - scrollContainer.clientHeight) < 40;
    }

    if (lastLineNewText && container.lastElementChild) {
        appendToLastTextNode(container.lastElementChild, lastLineNewText);
        lastLineNewText = null;
    }

    if (newLinesHtml) {
        const template = document.createElement('template');
        template.innerHTML = newLinesHtml;

        if (lastLineNewText) {
            prependToLastTextNode(template.content.firstElementChild, lastLineNewText);
        }

        for (const child of template.content.children) {
            container.appendChild(child);
        }
    }

    if (wasAtBottom && scrollContainer) {
        scrollContainer.scrollTop = scrollContainer.scrollHeight;
    }
}

function getChildCount(containerId) {
    const container = document.getElementById(containerId);
    if (!container)
        return 0;

    return container.childElementCount;
}

function clearChildren(containerId) {
    const container = document.getElementById(containerId);
    if (!container)
        return;

    while (container.lastChild) {
        container.removeChild(container.lastChild);
    }
}

function appendToLastTextNode(element, textToAppend) {
    for (let i = element.childNodes.length - 1; i >= 0; i--) {
        const node = element.childNodes[i];

        if (node.nodeType === Node.TEXT_NODE) {
            node.textContent += textToAppend;
            return node;
        }

        if (node.nodeType === Node.ELEMENT_NODE) {
            const found = appendToLastTextNode(node, textToAppend);
            if (found) {
                return found;
            }
        }
    }

    return null;
}

function prependToLastTextNode(element, textToAppend) {
    for (let i = element.childNodes.length - 1; i >= 0; i--) {
        const node = element.childNodes[i];

        if (node.nodeType === Node.TEXT_NODE) {
            node.textContent = textToAppend + node.textContent;
            return node;
        }

        if (node.nodeType === Node.ELEMENT_NODE) {
            const found = prependToLastTextNode(node, textToAppend);
            if (found) {
                return found;
            }
        }
    }

    return null;
}

// Suppress the textarea newline only for translation editor shortcuts.
function configureTranslationShortcuts(element) {
    element.onkeydown = function (event) {
        if (!element.readOnly && !event.isComposing && event.key === "Enter" &&
            event.ctrlKey && !event.altKey && !event.metaKey) {
            event.preventDefault();
        }
    };
}

function printTwoFactorBackupCodes(account, codes) {
    const frame = document.createElement("iframe");
    frame.style.position = "fixed";
    frame.style.width = "0";
    frame.style.height = "0";
    frame.style.border = "0";
    document.body.appendChild(frame);

    const doc = frame.contentDocument;
    doc.documentElement.lang = "en";
    doc.title = "Thrive Account backup codes";

    const heading = doc.createElement("h1");
    heading.textContent = doc.title;
    const accountDetails = doc.createElement("p");
    accountDetails.textContent = account;
    const instructions = doc.createElement("p");
    instructions.textContent =
        "Keep these codes somewhere safe, separately from your authenticator. Each code works once.";
    const codeList = doc.createElement("ul");
    for (const code of codes) {
        const item = doc.createElement("li");
        item.textContent = code;
        codeList.appendChild(item);
    }
    doc.body.append(heading, accountDetails, instructions, codeList);
    frame.contentWindow.onafterprint = () => frame.remove();
    frame.contentWindow.focus();
    frame.contentWindow.print();
}
