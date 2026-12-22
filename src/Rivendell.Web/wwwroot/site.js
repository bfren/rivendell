// Copy buttons. One handler for the whole page, so that it also works for what htmx puts in later. Browsers allow
// copying only over HTTPS or on localhost, so site.css hides the buttons unless this adds the class.
if (navigator.clipboard) {
  document.documentElement.classList.add("can-copy");
  document.addEventListener("click", async (e) => {
    const button = e.target.closest("[data-copy]");
    if (!button) return;
    await navigator.clipboard.writeText(button.dataset.copy);
    const icon = button.querySelector("use");
    const file = "/lib/bootstrap-icons/bootstrap-icons.svg";
    icon.setAttribute("href", file + "#check2");
    button.classList.add("text-green");
    setTimeout(() => {
      icon.setAttribute("href", file + "#copy");
      button.classList.remove("text-green");
    }, 1000);
  });
}
