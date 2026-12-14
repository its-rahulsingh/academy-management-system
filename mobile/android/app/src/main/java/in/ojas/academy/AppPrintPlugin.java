package in.ojas.academy;

import android.content.Context;
import android.print.PrintAttributes;
import android.print.PrintManager;
import android.webkit.WebView;

import com.getcapacitor.JSObject;
import com.getcapacitor.Plugin;
import com.getcapacitor.PluginCall;
import com.getcapacitor.PluginMethod;
import com.getcapacitor.annotation.CapacitorPlugin;

/**
 * window.print() for the website inside the app (client/src/app/core/native-app.ts): receipts, report cards and registers.
 * Opens Android's print dialog for the current page, which can also save it as a PDF.
 */
@CapacitorPlugin(name = "AppPrint")
public class AppPrintPlugin extends Plugin {
    @PluginMethod
    public void print(PluginCall call) {
        String name = call.getString("name", "Document");
        getActivity().runOnUiThread(() -> {
            PrintManager printManager = (PrintManager) getActivity().getSystemService(Context.PRINT_SERVICE);
            WebView webView = getBridge().getWebView();
            printManager.print(name, webView.createPrintDocumentAdapter(name), new PrintAttributes.Builder().build());
            call.resolve();
        });
    }

    /**
     * Whether this build can receive push notifications: only when it was built with the Firebase file
     * (android/app/google-services.json, see mobile/README.md). Without it, registering would crash the app.
     */
    @PluginMethod
    public void pushReady(PluginCall call) {
        Context context = getContext();
        int firebase = context.getResources().getIdentifier("google_app_id", "string", context.getPackageName());
        JSObject result = new JSObject();
        result.put("ready", firebase != 0);
        call.resolve(result);
    }
}
