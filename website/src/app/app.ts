import { Component, ElementRef, HostListener, signal, viewChild } from '@angular/core';
import { Icon } from './icon';
import { release } from './release.generated';

@Component({
  selector: 'app-root',
  imports: [Icon],
  templateUrl: './app.html',
  styleUrl: './app.scss',
})
export class App {
  protected readonly release = release;
  protected readonly windowsRelease: { version: string; downloadUrl: string } | null = release.windows;
  private readonly windowsPackagePath = this.windowsRelease ? new URL(this.windowsRelease.downloadUrl).pathname : '';
  protected readonly windowsFormat = this.windowsPackagePath.split('.').pop()?.toUpperCase();
  protected readonly windowsIsX64 = /[-_.]x64\./i.test(this.windowsPackagePath);
  protected readonly fileSize = release.fileSizeBytes ? (release.fileSizeBytes / 1_000_000).toFixed(1) + ' MB' : null;
  protected readonly menuOpen = signal(false);
  protected readonly selectedScreen = signal(0);
  private readonly privacyDialog = viewChild.required<ElementRef<HTMLDialogElement>>('privacyDialog');
  protected readonly screens = [
    { name: 'Your library', image: 'images/app-library.png', title: 'All your favorites. One little home.',
      description: 'Your downloads and device music, together in All music. Sync when you choose, find a favorite, and let the day find its rhythm.',
      alt: 'Nar Htaung Lite home screen with the Sync device music button and music library', icon: 'music' },
    { name: 'Device folders', image: 'images/app-local-music.png', title: 'Already on your phone. Now in your player.',
      description: 'Sync songs into groups named after their folders. Add downloads to a group while keeping every file in its own place.',
      alt: 'Music device-folder group showing local songs and an app download together', icon: 'collection' },
    { name: 'Lyrics', image: 'images/app-lyrics.png', title: 'Follow the words. Feel the song.',
      description: 'Open full-screen synced lyrics, tap a line to seek, or adjust timing for an intro. Chosen lyrics stay available offline.',
      alt: 'Nar Htaung Lite full-screen lyrics with the current line highlighted', icon: 'headphones' },
    { name: 'Downloads', image: 'images/app-downloads.png', title: 'Your next listen, in order.',
      description: 'The current song stays first. Pause, resume, or cancel the queue; finished songs move to Saved. Large playlists stay easy to browse.',
      alt: 'Nar Htaung Lite download queue with per-song controls and status filters', icon: 'download' },
  ];
  protected readonly releaseHighlights = [
    { icon: 'music', title: 'Play music already on your device', description: 'Tap Sync device music to find Android-indexed audio and group it by folder. Audio access is requested only when you tap Sync.' },
    { icon: 'collection', title: 'Folder groups without moving files', description: 'Local songs and app downloads can share a group. Downloads stay in app storage, and original device files stay untouched.' },
    { icon: 'download', title: 'Download playlists and Mixes', description: 'Paste a YouTube or YouTube Music playlist link, preview its tracks, and download all or a selection. Mixes show up to 50 tracks.' },
    { icon: 'headphones', title: 'Synced lyrics, your way', description: 'Read full-screen lyrics, tap timed lines to seek, choose a better match, and adjust timing. Saved choices open offline.' },
    { icon: 'play', title: 'Pause, resume, and cancel downloads', description: 'Control one song or the whole queue. Android download notifications keep progress and controls available outside the app.' },
    { icon: 'check', title: 'Save a video once', description: 'Individual downloads and playlists reuse saved video IDs. Adding the same song to another collection does not create another audio file.' },
    { icon: 'collection', title: 'A smoother queue and simpler cleanup', description: 'See the current transfer first, browse large queues with fewer redraws, and select several tracks or collections to remove together.' },
    { icon: 'spark', title: 'Better search and safer storage', description: 'Search as you type, keep full titles with short storage names, and save smaller cover artwork without re-encoding the downloaded audio.' },
  ];
  protected readonly faqs = [
    { question: 'Does it work without an internet connection?', answer: 'Yes. Downloaded songs, synced device audio, collections, and saved lyrics work offline. Searching, downloading new tracks, and looking up lyrics need an internet connection.' },
    { question: 'Can it play songs already on my phone?', answer: 'Yes. Tap Sync device music on Home or Collections to find audio in Android’s media index. Songs appear in groups named after their folders, and All music brings your downloads and synced songs together.' },
    { question: 'When does it ask for access to my music?', answer: 'Only when you tap Sync device music, if audio access is needed. Opening the app does not request audio permission or start a device scan. If you deny access, the existing library stays unchanged.' },
    { question: 'Will folder groups move or delete my original files?', answer: 'No. Folder groups are lists inside the app. Downloads added to them stay in app storage. Removing a synced song from the library leaves its original file in place; Sync can find it again. Deleting an app download does delete that app-owned audio file.' },
    { question: 'Can I download a whole playlist?', answer: 'Paste a YouTube or YouTube Music playlist share link into Search. Preview the tracks, select what you want, and optionally add them to a collection. Already saved video IDs are reused. YouTube Mix links show a snapshot of up to 50 tracks.' },
    { question: 'Will every song have synced lyrics?', answer: 'Lyrics depend on availability from LRCLIB. The app can show synced or plain lyrics, let you choose a match, and adjust timing for an intro. Once saved, those lyrics are available offline.' },
    { question: 'Which devices can run it?', answer: 'This APK supports ' + release.architecture + ' devices running Android ' + release.minimumAndroidVersion + ' or later. An iPhone download is not available yet.' },
    { question: 'What is an APK, and how do I install it?', answer: 'An APK is the installation file for an Android app. Download it, open it from your browser or Downloads folder, and follow Android’s installation prompts. Android may ask you to allow installation from the browser you used.' },
    { question: 'Can I keep my downloads when updating?', answer: 'Install the new APK as an update to the existing app, using the same signing key. Keep the app installed and do not clear its storage. Android must accept it as an update for the existing private library to remain available.' },
    { question: 'Do I need an account?', answer: 'No account is needed. Music-library records, collections, and saved lyric choices are stored on your device.' },
  ];
  protected selectScreen(index: number): void { this.selectedScreen.set(index); }
  protected navigateScreens(event: KeyboardEvent, index: number): void {
    let next: number;
    switch (event.key) {
      case 'ArrowRight': next = (index + 1) % this.screens.length; break;
      case 'ArrowLeft': next = (index - 1 + this.screens.length) % this.screens.length; break;
      case 'Home': next = 0; break;
      case 'End': next = this.screens.length - 1; break;
      default: return;
    }
    event.preventDefault();
    this.selectedScreen.set(next);
    document.getElementById('screen-tab-' + next)?.focus();
  }
  protected closeMenu(): void { this.menuOpen.set(false); }
  @HostListener('document:keydown.escape') onEscape(): void { this.closeMenu(); }
  protected openPrivacy(): void { this.privacyDialog().nativeElement.showModal(); }
  protected closePrivacy(): void { this.privacyDialog().nativeElement.close(); }
  protected dismissBackdrop(event: MouseEvent): void { if (event.target === event.currentTarget) this.closePrivacy(); }
}
