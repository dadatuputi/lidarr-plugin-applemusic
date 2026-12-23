"""Drives Lidarr's web pages in a real browser, the way a person sets the plugin up."""
import pathlib

from playwright.sync_api import sync_playwright


class Browser:
    def __init__(self, url, shots):
        self.url, self.shots = url, pathlib.Path(shots)
        self.shots.mkdir(parents=True, exist_ok=True)

    def __enter__(self):
        self._pw = sync_playwright().start()
        # GitHub's runners come with Chrome, so nothing is downloaded.
        self._browser = self._pw.chromium.launch(channel="chrome")
        self.page = self._browser.new_page(viewport={"width": 1280, "height": 1400})
        self.page.set_default_timeout(30_000)
        return self

    def __exit__(self, kind, *_):
        if kind:
            self.shot("failure")
        self._browser.close()
        self._pw.stop()

    def shot(self, name):
        self.page.screenshot(path=self.shots / f"{name}.jpg", type="jpeg", quality=60)

    def press(self, button):
        self.page.get_by_role("button", name=button, exact=True).last.click()

    def group(self, label):
        """The form row with this label."""
        return self.page.locator(f'xpath=//label[normalize-space()="{label}"]/..').last

    def install_plugin(self, repo_url):
        self.page.goto(f"{self.url}/system/plugins")
        self.page.locator('input[name="repoUrl"]').fill(repo_url)
        self.page.get_by_role("button", name="Install", exact=True).click()
        self.page.get_by_text("Restart Required").first.wait_for(timeout=90_000)
        self.shot("1-plugin-installed")

    def open_new_list(self):
        self.page.goto(f"{self.url}/settings/importlists")
        self.page.locator('[class*="addList"]').first.click()
        tile = self.page.get_by_text("Apple Music Playlist", exact=True)
        tile.wait_for()
        tile.scroll_into_view_if_needed()
        self.shot("2-choose-list")
        self.page.locator('[class*="AddImportListItem"][class*="list"]').filter(has=tile).locator('[class*="underlay"]').click()
        self.group("Playlist URLs").wait_for()

    def type_tags(self, label, *values):
        box = self.group(label).locator("input").last
        for value in values:
            box.fill(value)
            box.press("Enter")
            self.page.wait_for_timeout(400)  # Lidarr ignores a second Enter within 250 ms

    def tags(self, label):
        # A tag is a few nested elements with the same text.
        texts = self.group(label).locator('[class*="TagInputTag"]').all_inner_texts()
        return list(dict.fromkeys(t.strip() for t in texts if t.strip()))

    def choose(self, label, option):
        self.group(label).locator('[class*="enhancedSelect"]').first.click()
        self.page.get_by_text(option, exact=True).last.click()

    def press_and_wait(self, button, path):
        with self.page.expect_response(lambda r: r.request.method == "POST" and r.url.split("?")[0].endswith(path),
                                       timeout=240_000) as got:
            self.press(button)
        return got.value
