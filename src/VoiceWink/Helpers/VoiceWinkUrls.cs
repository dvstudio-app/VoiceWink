namespace VoiceWink.Helpers;

/// <summary>
/// External URLs the app links to — centralized so the CTAs move with one edit
/// when the LemonSqueezy merchant profile or marketing site is restructured.
///
/// <para>The <c>voicewink.app</c> marketing domain is the stable surface. The
/// <c>/</c>, <c>/buy</c>, <c>/byok-setup</c>, <c>/microphone-check</c> and <c>/for-it</c> paths are a frozen contract owned by the
/// <c>voicewink-site</c> web repo — they are baked into every shipped installer and must never
/// be renamed. (<c>/trial</c> was one of them until LIC-21, 2026-09-06: no build after v1.76.368
/// emits it, and the site keeps the route answering only for the installers already in the
/// field — it is not a reason to restore a trial-key URL here.) Per the SITE-1 decision
/// (docs/plans/2026-06-17-2227-voicewink-marketing-commerce-site/50-decision.md),
/// <c>/buy</c> is a <b>302 to <c>/pricing</c></b> (not a 301 to a checkout): tier
/// selection happens on the pricing page, and the per-variant LS checkout URLs live
/// only in the site repo. Shipping a direct LS variant URL from the app would
/// hard-code the current variant id into every old installer forever.</para>
///
/// <para><b>The <c>?src=app-…</c> query string is the link's source tag</b> (2026-09-18). A click from
/// inside a desktop app reaches the browser with no referrer, so on the site's own analytics every
/// visit from these links read as "Direct" — indistinguishable from a typed address. The site's
/// first-party beacon reads the <c>src</c> parameter on the page it lands on and files the visit
/// under it; the tag must be one of the beacon's closed list (dvstudio-metrics
/// <c>beacon/src/lib.js</c>, <c>SOURCE_TAGS</c> — the app-published tags are <c>app</c>,
/// <c>app-buy</c>, <c>app-byok</c>, <c>app-reinstall</c>, <c>app-share</c> and <c>app-mic</c>; the list also carries the site's other
/// channels, <c>msstore</c>, <c>hn</c>, the directories…), anything else is discarded by the site, so
/// a new tag here is a Worker deploy there first. The tag names where the link was published, never
/// the user; the website's Cookie Notice (v8) and Privacy Policy §6 say so. The site's <c>/buy</c>
/// redirect keeps the query string (measured 2026-09-18: <c>/buy?src=probe</c> answers
/// <c>302 /?src=probe#pricing</c>, and the website's deploy smoke pins it). The PATHS stay the frozen
/// contract above; the query string is not part of it. <b>Every voicewink.app link the app opens goes
/// through this class</b> (pinned by <c>VoiceWinkUrlsTests</c>), with ONE deliberate exception: the
/// Legal page's "View in browser" link to <c>/legal/&lt;slug&gt;-v&lt;n&gt;</c> stays untagged because
/// the beacon is not loaded on <c>/legal/*</c> (the versioned copies the app opens carry no tracker —
/// verified live 2026-09-18), so a tag there would be recorded by nothing.</para>
/// </summary>
internal static class VoiceWinkUrls
{
    /// <summary>Marketing landing page.</summary>
    public const string Marketing = "https://voicewink.app/?src=app";

    /// <summary>The landing page's FAQ section, behind Help (UI-56); the site must keep the <c>#faq</c> anchor, and the link shares the <c>app</c> tag.</summary>
    public const string Help = "https://voicewink.app/?src=app#faq";

    /// <summary>The landing page as the License page's "Tell a friend" shares it (LNC-14) — tagged
    /// <c>app-share</c> so a visit from a shared link is told from a click inside the app.</summary>
    public const string Share = "https://voicewink.app/?src=app-share";

    /// <summary>
    /// Buy-a-license CTA. Once <c>voicewink.app/buy</c> is wired up it 302s at the web
    /// layer to <c>/pricing</c>, where the per-variant LemonSqueezy checkout links live —
    /// avoiding a hard-coded variant URL baked into old installers. The mapping is owned
    /// by the <c>voicewink-site</c> repo (see the class remarks).
    /// </summary>
    public const string Buy = "https://voicewink.app/buy?src=app-buy";

    // No trial-key URL: the free trial is local and needs no key (LIC-21, owner decision
    // 2026-09-06 — the Lemon Squeezy $0 trial variant and its /trial route were retired; free keys
    // for testers are 100 %-off discount codes on the paid variants, handed out by the owner).

    /// <summary>User-facing BYOK / self-serve setup guide.</summary>
    public const string ByokSetup = "https://voicewink.app/byok-setup?src=app-byok";

    /// <summary>
    /// The install page, opened by the legal-bundle dialog's "exit and reinstall" button. Tagged
    /// <c>app-reinstall</c> so those arrivals can be told from the ordinary install traffic.
    /// </summary>
    public const string Reinstall = "https://voicewink.app/install?src=app-reinstall";

    /// <summary>Steps for turning off noise cancellation, opened from the microphone test's cut-found card (AUD-52).</summary>
    public const string MicrophoneHelp = "https://voicewink.app/microphone-check?src=app-mic";

    /// <summary>What the app does on a PC, for IT teams, behind About's Help card (SITE-5); the link shares the <c>app</c> tag.</summary>
    public const string ForIt = "https://voicewink.app/for-it?src=app";

    /// <summary>Support contact (REL-3 "Report a problem"). Routed via the DV Studio domain.</summary>
    public const string SupportEmail = "support@dvstudio.app";

    /// <summary>
    /// VoiceWink's Microsoft Store listing, opened in the Store app — the target of the one-time
    /// "Rate VoiceWink in the Microsoft Store" line and of "Leave a review" (LNC-14). The LISTING, not
    /// the <c>ms-windows-store://review/</c> URI: Microsoft documents that URI by Store ID with MSIX
    /// examples only, and no Microsoft page shows it opening the rating dialog for an MSI/EXE product
    /// like this one, so the owner's rule was to link the listing (where the rating sits) until a test
    /// on a Store install shows otherwise.
    /// </summary>
    public const string StoreListing = $"ms-windows-store://pdp/?ProductId={StoreProductId}";

    /// <summary>The same listing on the web — opened when the Store app cannot be started (an edition
    /// without the Store, where the website installer is the only way in).</summary>
    public const string StoreListingWeb = $"https://apps.microsoft.com/detail/{StoreProductId}";

    /// <summary>VoiceWink's Microsoft Store product ID — the ONE spelling, behind both listing links.</summary>
    public const string StoreProductId = "XP9K0LN0WBCPT0";

    /// <summary>The public source repository — the About card's "Source code (GPL v3)" link and the
    /// License page's "Star on GitHub" (LNC-14).</summary>
    public const string GitHubRepository = "https://github.com/dvstudio-app/VoiceWink";

    /// <summary>
    /// LemonSqueezy self-serve order lookup — where users recover a lost license key
    /// via the email they purchased with.
    /// </summary>
    public const string LostKey = "https://app.lemonsqueezy.com/my-orders";

    /// <summary>
    /// LemonSqueezy customer portal — subscription / receipts / email update.
    /// Until the LS merchant profile is provisioned, this forwards to
    /// <see cref="LostKey"/> so there's a single source of truth for the placeholder
    /// URL (no silent drift between two "same today, different tomorrow" constants).
    /// Swap to its own const when the real portal slug lands.
    /// </summary>
    public static string CustomerPortal => LostKey;
}
