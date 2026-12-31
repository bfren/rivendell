// Copy buttons. One handler for the whole page, so that it also works for what htmx puts in later. Browsers allow
// copying only over HTTPS or on localhost, so site.css hides the buttons unless this adds the class.
if (navigator.clipboard) {
  document.documentElement.classList.add("can-copy");
  document.addEventListener("click", async (e) => {
    const button = e.target.closest("[data-copy], [data-copy-from]");
    if (!button) return;
    const { copy, copyFrom } = button.dataset;
    await navigator.clipboard.writeText(copy ?? document.getElementById(copyFrom).textContent);
    const icon = button.querySelector("use");
    const old = (button.dataset.icon ??= icon.getAttribute("href")); // a second click finds the tick
    icon.setAttribute("href", "/lib/bootstrap-icons/bootstrap-icons.svg#check2");
    button.classList.add("text-green");
    setTimeout(() => {
      icon.setAttribute("href", old);
      button.classList.remove("text-green");
    }, 1000);
  });
}

// A button's tooltip is for a mouse. A tap counts as pointing at the button too, and would leave it open. One that also
// opens on focus works with a tap, because the next tap elsewhere closes it (#289)
let mouse = true;
document.addEventListener("pointerover", (e) => (mouse = e.pointerType === "mouse"), true);
document.addEventListener("show.bs.tooltip", (e) => {
  if (!mouse && e.target.dataset.bsTrigger === "hover") e.preventDefault();
});

// While a change is being sent, nothing on the page can be clicked or typed in, or the reply would lose it, and the change
// can't be sent twice. The menu still works. The popup waits a moment, so that it doesn't flash when the reply is quick.
const content = document.querySelector(".page-body"); // htmx replaces what is in it, but not this
let waiting = null;
let focused = null;
let limit = null;
function block(text) {
  focused = document.activeElement;
  content.inert = true;
  closePopups(); // they are about an earlier change
  clearTimeout(waiting);
  waiting = setTimeout(() => popup("busy", text), 300);
}
function unblock() {
  if (!content.inert) return;
  content.inert = false;
  clearTimeout(waiting);
  clearTimeout(limit);
  tabler.Toast.getInstance(document.getElementById("busy"))?.hide(); // only this, because an error may be on already
  if (document.activeElement === document.body && focused?.isConnected) focused.focus({ preventScroll: true });
}
document.addEventListener("htmx:before:request", (e) => {
  const { request, sourceElement } = e.detail.ctx;
  if (request.method === "POST") block(sourceElement.dataset.busy ?? "Saving…");
  else closePopups(); // an error about an earlier try
});
document.addEventListener("htmx:after:request", (e) => {
  const { ctx } = e.detail;
  if (ctx.request.method !== "POST") return;
  unblock(); // before the swap, which moves the focus
  // a page asked for earlier may have replaced it since, and htmx drops a reply that has nowhere to go
  ctx.target = document.getElementById("main");
});
document.addEventListener("htmx:finally:request", (e) => {
  if (e.detail.ctx.request.method === "POST") unblock(); // if there was no answer
});

// A form that the browser sends itself. It is unblocked after going back to it, or after a while in case loading was
// stopped, which nothing reports.
document.addEventListener("submit", (e) => {
  if (e.defaultPrevented) return;
  block("Please wait…");
  limit = setTimeout(unblock, 30000);
});
window.addEventListener("pageshow", unblock);

// Editing in place (#75). Opening a form closes any other, because saving one would lose what was typed in the rest.
document.addEventListener("htmx:before:request", (e) => {
  const { ctx } = e.detail;
  if (!ctx.sourceElement.matches("[data-open], [data-close]")) return;
  // a refused save shows errors on other records too, which must go with its form, so load every record again. They are
  // in a div, but the Delete buttons are red as well (#137)
  if (document.querySelector("td div.text-danger")) {
    ctx.target = document.getElementById("main");
    ctx.select = "#main";
    return;
  }
  if (ctx.sourceElement.matches("[data-close]")) return;
  document.querySelectorAll("[data-close]").forEach((x) => x.click());
});

// What is above a record can change size, such as the status after a save or a form that closes, so scroll to keep the
// one that was clicked where it was. If it has gone, keep the one after it, or the one before. site.css turns off the
// browser's own way of doing this, which would move the page as well.
let clicked = null;
document.addEventListener("click", (e) => {
  // not the clicks above, nor those in what opens over the page: a list, a dialog or a popup
  if (e.isTrusted && e.target.closest("#main")) clicked = e.target.closest("[id^=record-]:not(a)")?.id;
});
let swaps = 0; // one row can open while another closes, so measure only before the first
let places = [];
let chosen = null; // the select whose list had the focus
document.addEventListener("htmx:before:swap", () => {
  const list = document.activeElement?.closest(".combobox-toggle");
  if (list) chosen = list.previousElementSibling.id;
  if (swaps++ > 0) return;
  const place = document.getElementById(clicked);
  places = [place, place?.nextElementSibling, place?.previousElementSibling]
    .filter((x) => x?.id)
    .map((x) => ({ id: x.id, top: x.getBoundingClientRect().top }));
  tabler.dispose(document.getElementById("main")); // or a tooltip or an open list would be left behind
});
document.addEventListener("htmx:finally:swap", () => {
  swaps = Math.max(0, swaps - 1); // a reply that can't be read has no before:swap
  tabler.init(); // before measuring, because a text box grows to fit its text
  if (chosen && document.activeElement === document.body) document.getElementById(chosen)?.focus({ preventScroll: true });
  chosen = null;
  focusList();
  const old = places.find((x) => document.getElementById(x.id));
  if (!old) return;
  const top = document.getElementById(old.id).getBoundingClientRect().top;
  window.scrollBy({ top: top - old.top });
  // a form that has just opened, or come back with a mistake, must be on the screen: all of it if it fits, or else the
  // field to type in. One that only loaded again has no autofocus, and stays where it is
  const active = document.activeElement;
  const field = (active?.matches(".combobox-toggle") ? active.previousElementSibling : active)
    ?.closest("[id^=record-] [autofocus]");
  field?.closest("[id^=record-]").scrollIntoView({ block: "nearest" });
  field?.closest(".mb-3").scrollIntoView({ block: "nearest" });
  // what is wrong is at the top of the form if it isn't about a field
  if (!field?.matches(".is-invalid")) field?.form.querySelector(".alert-danger")?.scrollIntoView({ block: "nearest" });
});

// A select that has the focus before Tabler puts its own list in its place passes it on only when it gets it (#82)
function focusList() {
  if (document.activeElement?.matches(".combobox-native")) document.activeElement.nextElementSibling.focus();
}
focusList();

// Tabler leaves the focus on the button, where Escape does nothing and the arrow keys start from the top
document.addEventListener("shown.bs.combobox", (e) => {
  const list = document.getElementById(e.target.nextElementSibling.getAttribute("aria-controls"));
  list.querySelector(".selected")?.focus({ preventScroll: true });
});

// Text that is one line, but is shown on as many as it needs: Enter sends the form, as in any other field (#83)
document.addEventListener("keydown", (e) => {
  if (e.key !== "Enter" || e.isComposing || !e.target.matches("[data-one-line]")) return;
  e.preventDefault();
  e.target.form.requestSubmit();
});

// Popups (#81), one at a time
function closePopups() {
  document.querySelectorAll(".toast").forEach((x) => tabler.Toast.getInstance(x)?.hide());
}
function popup(id, text) {
  closePopups();
  const toast = document.getElementById(id);
  toast.querySelector("[data-text]").textContent = text;
  tabler.Toast.getOrCreateInstance(toast).show();
}

// What a form has done is in a cookie, because the reply was a redirect to this page (Respond.DoneCookie)
function takeDone() {
  const done = document.cookie.match(/(?:^|; )rivendell-done=(\w+)/)?.[1];
  if (done) document.cookie = "rivendell-done=; Path=/; Max-Age=0; SameSite=Strict";
  return done;
}
function showDone() {
  const done = takeDone();
  if (done) popup("done", done);
}
showDone();
document.addEventListener("htmx:finally:request", showDone);

// An error leaves the page as it is, so that what was typed isn't lost. A refused save (422) isn't an error: it is the
// form again, with what is wrong with it. If the change worked and only the page after it failed, say that, or it might
// be sent again
function failed(field, message) {
  const done = takeDone();
  putBack(field);
  popup("failed", done ? `${done}, but the page couldn't be shown again. Load it again to see the change.` : message);
}
// A field that loads the form again goes back to what it was, because the other fields are still for that: the address of
// an A record could be saved as the text of a TXT record
function putBack(field) {
  if (field.matches("select")) {
    for (const x of field.options) x.selected = x.defaultSelected;
    tabler.Combobox.getInstance(field)?.sync();
  } else if (field.matches("[type=checkbox]")) field.checked = field.defaultChecked;
}
document.addEventListener("htmx:after:request", (e) => {
  const { response, text } = e.detail.ctx;
  if (response.status < 400 || response.status === 422) return;
  e.preventDefault();
  const page = new DOMParser().parseFromString(text, "text/html");
  // the page for a request with no user has no alert (NoUser.plume)
  const message = page.querySelector("#main .alert > div, #main > p")?.textContent.trim();
  const other = response.status < 500 ? `Error ${response.status}` : noAnswer(e.detail.ctx);
  failed(e.detail.ctx.sourceElement, message ?? other);
});
// Also for a 5xx that isn't one of our pages: the proxy sent it, because Rivendell didn't answer in time
function noAnswer(ctx) {
  return ctx.request.method === "POST"
    ? "Rivendell didn't answer, so this may not have been saved. Load the page again to check."
    : "Rivendell didn't answer. Try again, or load the page again in case you have been logged out.";
}
document.addEventListener("htmx:error", (e) => {
  const { ctx } = e.detail;
  if (ctx) failed(ctx.sourceElement, noAnswer(ctx));
});

// Asking before a delete (#83)
document.addEventListener("htmx:confirm", (e) => {
  const { ctx, issueRequest, dropRequest } = e.detail;
  e.preventDefault();
  const dialog = document.getElementById("confirm");
  const modal = tabler.Modal.getOrCreateInstance(dialog);
  document.getElementById("confirm-title").textContent = ctx.confirm;
  document.getElementById("confirm-detail").textContent = ctx.sourceElement.dataset.confirmDetail ?? "";
  let yes = false;
  document.getElementById("confirm-yes").onclick = () => {
    yes = true;
    modal.hide();
  };
  dialog.addEventListener(
    "hidden.bs.modal",
    () => {
      ctx.sourceElement.querySelector("button")?.focus({ preventScroll: true });
      if (yes) issueRequest();
      else dropRequest();
    },
    { once: true },
  );
  modal.show();
});

// The box that ticks every record in an import, or none (#227). It has a dash in it when only some are ticked
const keepAll = document.getElementById("keep-all");
if (keepAll) {
  const boxes = [...document.querySelectorAll(".keep")];
  const showAll = () => {
    const ticked = boxes.filter((x) => x.checked).length;
    keepAll.checked = ticked === boxes.length;
    keepAll.indeterminate = ticked > 0 && ticked < boxes.length;
  };
  document.addEventListener("change", (e) => {
    if (e.target === keepAll) for (const x of boxes) x.checked = keepAll.checked;
    else if (e.target.matches(".keep")) showAll();
  });
  window.addEventListener("pageshow", showAll); // after going back, when the browser has put the ticks back
}
