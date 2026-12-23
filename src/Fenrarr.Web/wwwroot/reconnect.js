const modal = document.getElementById("components-reconnect-modal");

modal.addEventListener("components-reconnect-state-changed", (event) => {
  const state = event.detail.state;
  modal.dataset.state = state;
  if (state === "show") {
    if (!modal.open) modal.showModal();
  } else if (state === "hide") {
    modal.close();
  } else if (state === "failed") {
    document.addEventListener("visibilitychange", retryWhenVisible);
  } else if (state === "rejected") {
    // The server was restarted and no longer knows this page.
    location.reload();
  }
});

document.getElementById("reconnect-retry").addEventListener("click", retry);

async function retry() {
  document.removeEventListener("visibilitychange", retryWhenVisible);
  try {
    if (!(await Blazor.reconnect())) location.reload();
  } catch {
    document.addEventListener("visibilitychange", retryWhenVisible);
  }
}

async function retryWhenVisible() {
  if (document.visibilityState === "visible") await retry();
}
