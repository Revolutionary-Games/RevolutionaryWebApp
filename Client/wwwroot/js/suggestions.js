// Progressive enhancement for the server rendered suggestions site. Everything works without this script, this
// just avoids full page reloads for small actions like voting.
"use strict";

(function () {
    function updateToggle(form, data) {
        const button = form.querySelector("button");
        if (!button)
            return;

        button.setAttribute("aria-pressed", data.toggledOn ? "true" : "false");

        const count = button.querySelector("[data-sg-count]");
        if (count && typeof data.count === "number")
            count.textContent = String(data.count);

        if (form.dataset.sgToggle === "vote")
            button.classList.toggle("sg-vote-voted", data.toggledOn);

        if (button.dataset.sgOn && button.dataset.sgOff)
            button.textContent = data.toggledOn ? button.dataset.sgOn : button.dataset.sgOff;
    }

    function showError(message) {
        let alert = document.querySelector(".sg-main > .sg-alert-error[data-sg-script]");

        if (!alert) {
            alert = document.createElement("div");
            alert.className = "sg-alert sg-alert-error";
            alert.setAttribute("role", "alert");
            alert.dataset.sgScript = "true";
            document.querySelector(".sg-main")?.prepend(alert);
        }

        alert.textContent = message;
        alert.scrollIntoView({ block: "nearest" });
    }

    async function submitToggle(event) {
        const form = event.target;
        if (!(form instanceof HTMLFormElement) || !form.dataset.sgToggle)
            return;

        event.preventDefault();

        const button = form.querySelector("button");
        if (button)
            button.disabled = true;

        try {
            const response = await fetch(form.action, {
                method: "POST",
                body: new FormData(form),
                headers: { "Accept": "application/json" },
                credentials: "same-origin",
            });

            let data = null;
            try {
                data = await response.json();
            } catch {
                // Non-JSON error response
            }

            if (!response.ok || !data || data.ok === false) {
                showError(data?.message ?? `Request failed (${response.status}). Please reload and try again.`);
                return;
            }

            updateToggle(form, data);
        } catch (e) {
            // Fall back to a normal form submission if the request failed completely
            console.error("Failed to submit form with fetch, falling back to normal submit", e);
            form.submit();
        } finally {
            if (button)
                button.disabled = false;
        }
    }

    document.addEventListener("submit", submitToggle);

    // Base64url encoding (UTF-8) for passing drafts to the full editor in the URL fragment
    function encodeDraft(text) {
        const bytes = new TextEncoder().encode(text);
        let binary = "";
        for (const byte of bytes)
            binary += String.fromCharCode(byte);

        return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
    }

    // The full editor is a part of the main (JavaScript) app, so these buttons are only shown with JavaScript
    for (const button of document.querySelectorAll("[data-sg-full-editor]")) {
        button.hidden = false;
        button.addEventListener("click", () => {
            const parameters = [];

            const text = document.getElementById(button.dataset.sgTextInput ?? "");
            if (text && text.value)
                parameters.push("draft=" + encodeDraft(text.value));

            const title = document.getElementById(button.dataset.sgTitleInput ?? "");
            if (title && title.value)
                parameters.push("title=" + encodeDraft(title.value));

            // The fragment is not sent to the server
            window.location.href = button.dataset.sgFullEditor + (parameters.length > 0 ?
                "#" + parameters.join("&") : "");
        });
    }

    // Close open dropdowns (implemented with details elements) when clicking elsewhere
    document.addEventListener("click", (event) => {
        for (const details of document.querySelectorAll(".sg-filter[open], .sg-reaction-picker[open]")) {
            if (!details.contains(event.target))
                details.removeAttribute("open");
        }
    });
})();
