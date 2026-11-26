// Intercepts send actions on any page and asks the user to review sensitive content first.
(() => {
  const EDITABLE_SELECTOR =
    'textarea, input[type="text"], input:not([type]), [contenteditable=""], [contenteditable="true"], [role="textbox"]';

  // Set while the extension re-sends a message the user approved, so the handlers let it through.
  let bypass = false;
  let lastInput = null;
  let modal = null;

  function isEditable(el) {
    return el instanceof HTMLElement && el.matches(EDITABLE_SELECTOR);
  }

  function getText(el) {
    if (el.matches("textarea, input")) return el.value;
    return el.innerText || el.textContent || "";
  }

  function setText(el, text) {
    if (el.matches("textarea, input")) {
      // Use the native setter so frameworks such as React pick up the change.
      const proto = Object.getPrototypeOf(el);
      const setter = Object.getOwnPropertyDescriptor(proto, "value").set;
      setter.call(el, text);
    } else {
      el.textContent = text;
    }
    el.dispatchEvent(new Event("input", { bubbles: true }));
  }

  function isSendButton(button) {
    const hint = [
      button.getAttribute("aria-label"),
      button.getAttribute("data-testid"),
      button.getAttribute("title")
    ].join(" ");
    if (/unsend|cancel|stop/i.test(hint)) return false;
    return /send|submit/i.test(hint) || button.type === "submit";
  }

  function findSendButton(input) {
    const scope = input.closest("form") || document;
    return [...scope.querySelectorAll("button")].find(isSendButton) || null;
  }

  // Re-sends the message as if the user had pressed send.
  function sendAnyway(input) {
    bypass = true;
    try {
      const button = findSendButton(input);
      if (button) {
        button.click();
      } else {
        input.dispatchEvent(
          new KeyboardEvent("keydown", { key: "Enter", code: "Enter", keyCode: 13, bubbles: true, cancelable: true })
        );
      }
    } finally {
      bypass = false;
    }
  }

  function closeModal() {
    if (modal) {
      modal.remove();
      modal = null;
    }
    document.removeEventListener("keydown", onModalKey, true);
  }

  function onModalKey(event) {
    if (event.key === "Escape") {
      event.preventDefault();
      closeModal();
    }
  }

  function showWarning(input, findings) {
    closeModal();

    const overlay = document.createElement("div");
    overlay.className = "pii-guard-overlay";

    const dialog = document.createElement("div");
    dialog.className = "pii-guard-dialog";
    dialog.setAttribute("role", "alertdialog");
    dialog.setAttribute("aria-labelledby", "pii-guard-title");

    const title = document.createElement("h2");
    title.id = "pii-guard-title";
    title.className = "pii-guard-title";
    title.textContent = "Sensitive information detected";

    const intro = document.createElement("p");
    intro.className = "pii-guard-text";
    intro.textContent = `This message contains ${findings.length} item(s) and is about to be sent to ${location.hostname}.`;

    const list = document.createElement("ul");
    list.className = "pii-guard-list";
    for (const item of findings) {
      const li = document.createElement("li");
      const label = document.createElement("strong");
      label.textContent = item.label + ": ";
      li.appendChild(label);
      li.appendChild(document.createTextNode(PIIGuardDetector.mask(item.value)));
      list.appendChild(li);
    }

    const actions = document.createElement("div");
    actions.className = "pii-guard-actions";

    const buttons = [
      {
        text: "Redact & send",
        primary: true,
        run: () => {
          const text = PIIGuardDetector.redact(getText(input), findings);
          setText(input, text);
          closeModal();
          sendAnyway(input);
        }
      },
      {
        text: "Edit",
        run: () => {
          closeModal();
          input.focus();
        }
      },
      {
        text: "Send anyway",
        danger: true,
        run: () => {
          closeModal();
          sendAnyway(input);
        }
      },
      {
        text: "Cancel",
        run: () => {
          closeModal();
          input.focus();
        }
      }
    ];

    let firstButton = null;
    for (const def of buttons) {
      const button = document.createElement("button");
      button.type = "button";
      button.textContent = def.text;
      button.className = "pii-guard-btn";
      if (def.primary) button.classList.add("pii-guard-btn-primary");
      if (def.danger) button.classList.add("pii-guard-btn-danger");
      button.addEventListener("click", def.run);
      actions.appendChild(button);
      if (!firstButton) firstButton = button;
    }

    dialog.append(title, intro, list, actions);
    overlay.appendChild(dialog);
    document.documentElement.appendChild(overlay);
    modal = overlay;

    document.addEventListener("keydown", onModalKey, true);
    firstButton.focus();
  }

  // Returns true when the send was intercepted and the warning is showing.
  function interceptIfSensitive(input, onAllowed) {
    if (bypass || !input) return false;
    const findings = PIIGuardDetector.detect(getText(input));
    if (findings.length === 0) return false;
    showWarning(input, findings);
    return true;
  }

  // Enter sends a message in most chat apps. Shift+Enter inserts a newline.
  document.addEventListener(
    "keydown",
    (event) => {
      if (event.key !== "Enter" || event.shiftKey || event.isComposing || bypass) return;
      if (!isEditable(event.target)) return;
      if (interceptIfSensitive(event.target)) {
        event.preventDefault();
        event.stopImmediatePropagation();
      }
    },
    true
  );

  // Clicking a send button is the second way to send a message.
  document.addEventListener(
    "click",
    (event) => {
      if (bypass) return;
      const button = event.target instanceof Element ? event.target.closest("button, [role='button']") : null;
      if (!button || !isSendButton(button)) return;
      const input = lastInput && lastInput.isConnected ? lastInput : null;
      if (interceptIfSensitive(input)) {
        event.preventDefault();
        event.stopImmediatePropagation();
      }
    },
    true
  );

  document.addEventListener(
    "focusin",
    (event) => {
      if (isEditable(event.target)) lastInput = event.target;
    },
    true
  );
})();
