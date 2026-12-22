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

// The saves and deletes being sent. Not their forms, because one that loads again leaves the page while it is being sent.
const sending = new Set();
document.addEventListener("htmx:before:request", (e) => {
  if (e.detail.ctx.request.method === "POST") sending.add(e.detail.ctx);
});
document.addEventListener("htmx:finally:request", (e) => sending.delete(e.detail.ctx));

// Editing in place (#75). Opening a form closes any other, because saving one would lose what was typed in the rest.
document.addEventListener("htmx:before:request", (e) => {
  const { ctx } = e.detail;
  if (!ctx.sourceElement.matches("[data-open], [data-close]")) return;
  // the reply to a save or a delete replaces every record, so it would lose what was typed since
  if (sending.size > 0) return e.preventDefault();
  // a refused save shows errors on other records too, which must go with its form, so load every record again
  if (document.querySelector("td .text-danger")) {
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
  if (e.isTrusted) clicked = e.target.closest("[id^=record-]:not(a)")?.id; // not the clicks above
});
let swaps = 0; // one row can open while another closes, so measure only before the first
let places = [];
document.addEventListener("htmx:before:swap", () => {
  if (swaps++ > 0) return;
  const place = document.getElementById(clicked);
  places = [place, place?.nextElementSibling, place?.previousElementSibling]
    .filter((x) => x?.id)
    .map((x) => ({ id: x.id, top: x.getBoundingClientRect().top }));
});
document.addEventListener("htmx:finally:swap", () => {
  swaps = Math.max(0, swaps - 1); // a reply that can't be read has no before:swap
  const old = places.find((x) => document.getElementById(x.id));
  if (!old) return;
  const top = document.getElementById(old.id).getBoundingClientRect().top;
  window.scrollBy({ top: top - old.top });
  // a form that has just opened, or come back with a mistake, must be on the screen: all of it if it fits, or else the
  // field to type in. One that only loaded again has no autofocus, and stays where it is
  const field = document.activeElement?.closest("[id^=record-] [autofocus]");
  field?.closest("[id^=record-]").scrollIntoView({ block: "nearest" });
  field?.closest(".mb-3").scrollIntoView({ block: "nearest" });
  // what is wrong is at the top of the form if it isn't about a field
  if (!field?.matches(".is-invalid")) field?.form.querySelector(".alert-danger")?.scrollIntoView({ block: "nearest" });
});

// The browser sends a form again if its button is clicked twice, and shows only the second reply: "There is already a
// zone with this name", when the first click added it. Forms that htmx sends are not affected. It can be sent again
// after a while, in case loading was stopped, or after going back to it.
const sent = new Set();
document.addEventListener("submit", (e) => {
  if (e.defaultPrevented) return;
  if (sent.has(e.target)) return e.preventDefault();
  sent.add(e.target);
  setTimeout(() => sent.delete(e.target), 5000);
});
window.addEventListener("pageshow", () => sent.clear());
