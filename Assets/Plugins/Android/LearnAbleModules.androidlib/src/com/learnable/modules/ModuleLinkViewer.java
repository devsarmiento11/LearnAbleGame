package com.learnable.modules;

import android.app.Activity;
import android.app.Dialog;
import android.net.Uri;
import android.view.ViewGroup;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.webkit.WebResourceRequest;
import android.widget.Button;
import android.widget.LinearLayout;

public final class ModuleLinkViewer {
    private static boolean allowed(String url) {
        Uri uri = Uri.parse(url);
        return ("https".equalsIgnoreCase(uri.getScheme()) || "http".equalsIgnoreCase(uri.getScheme()))
            && uri.getHost() != null && uri.getUserInfo() == null;
    }
    public static void open(Activity activity, String url) {
        if (!allowed(url)) return;
        activity.runOnUiThread(() -> {
            if (activity.isFinishing()) return;
            Dialog dialog = new Dialog(activity);
            LinearLayout layout = new LinearLayout(activity);
            layout.setOrientation(LinearLayout.VERTICAL);
            LinearLayout bar = new LinearLayout(activity);
            WebView web = new WebView(activity);
            web.getSettings().setJavaScriptEnabled(true);
            web.getSettings().setDomStorageEnabled(true);
            web.getSettings().setAllowFileAccess(false);
            web.getSettings().setAllowContentAccess(false);
            web.getSettings().setSupportZoom(true);
            web.getSettings().setBuiltInZoomControls(true);
            web.getSettings().setDisplayZoomControls(false);
            web.getSettings().setUseWideViewPort(true);
            web.getSettings().setLoadWithOverviewMode(true);
            web.setWebViewClient(new WebViewClient() {
                @Override public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                    return !allowed(request.getUrl().toString());
                }
                @Override public boolean shouldOverrideUrlLoading(WebView view, String target) {
                    return !allowed(target);
                }
            });
            add(bar, "Zoom +", () -> web.zoomIn());
            add(bar, "Zoom -", () -> web.zoomOut());
            add(bar, "Back", () -> { if (web.canGoBack()) web.goBack(); else dialog.dismiss(); });
            add(bar, "Close", dialog::dismiss);
            layout.addView(bar);
            layout.addView(web, new LinearLayout.LayoutParams(-1, 0, 1));
            dialog.setContentView(layout);
            dialog.setOnDismissListener(d -> {
                web.stopLoading();
                layout.removeView(web);
                web.destroy();
            });
            dialog.show();
            dialog.getWindow().setLayout(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT);
            web.loadUrl(url);
        });
    }
    private static void add(LinearLayout bar, String text, Runnable action) {
        Button button = new Button(bar.getContext());
        button.setText(text);
        button.setOnClickListener(v -> action.run());
        bar.addView(button, new LinearLayout.LayoutParams(0, -2, 1));
    }
}
