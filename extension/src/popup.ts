export {};

const status = document.getElementById("status")!;
const show = async () => {
  const { connected } = await chrome.storage.session.get("connected");
  status.textContent = connected ? "Connected to the Clickloom app." : "Not connected. Start the Clickloom app on this PC.";
};
chrome.storage.session.onChanged.addListener(show);
void chrome.runtime.sendMessage("connect");
void show();
