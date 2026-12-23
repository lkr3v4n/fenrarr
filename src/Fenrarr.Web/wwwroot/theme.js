// Loaded before the page is drawn, so that the chosen theme does not flash.
(() => {
  const key = "fenrarr.theme";
  const root = document.documentElement;
  root.dataset.theme = localStorage.getItem(key) === "light" ? "light" : "dark";
  document.addEventListener("click", (event) => {
    if (event.target.closest?.("[data-theme-toggle]")) {
      root.dataset.theme = root.dataset.theme === "light" ? "dark" : "light";
      localStorage.setItem(key, root.dataset.theme);
    }
  });
})();
