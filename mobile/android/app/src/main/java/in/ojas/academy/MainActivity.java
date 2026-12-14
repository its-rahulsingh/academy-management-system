package in.ojas.academy;

import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.os.Build;
import android.os.Bundle;
import android.view.ViewGroup;
import android.webkit.CookieManager;

import androidx.core.content.ContextCompat;

import androidx.core.graphics.Insets;
import androidx.core.view.ViewCompat;
import androidx.core.view.WindowInsetsCompat;

import com.getcapacitor.BridgeActivity;

public class MainActivity extends BridgeActivity {
    @Override
    public void onCreate(Bundle savedInstanceState) {
        registerPlugin(AppPrintPlugin.class);
        super.onCreate(savedInstanceState);

        // Notifications arrive in one channel the user can recognise (and silence) in the phone's settings.
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            NotificationChannel updates = new NotificationChannel("updates", "Academy updates", NotificationManager.IMPORTANCE_HIGH);
            updates.setDescription("Fees, marks, attendance, homework and notices");
            getSystemService(NotificationManager.class).createNotificationChannel(updates);
        }

        // The strips behind the status and navigation bars take the brand colour, with light icons on it.
        getWindow().getDecorView().setBackgroundColor(ContextCompat.getColor(this, R.color.app_bars));
        androidx.core.view.WindowInsetsControllerCompat barIcons =
            new androidx.core.view.WindowInsetsControllerCompat(getWindow(), getWindow().getDecorView());
        barIcons.setAppearanceLightStatusBars(false);
        barIcons.setAppearanceLightNavigationBars(false);

        // Android 15 and later draw apps behind the status and navigation bars. Keep the website between them, and above
        // the keyboard, so headers and Save buttons are never hidden.
        ViewCompat.setOnApplyWindowInsetsListener(getBridge().getWebView(), (view, windowInsets) -> {
            Insets bars = windowInsets.getInsets(WindowInsetsCompat.Type.systemBars() | WindowInsetsCompat.Type.displayCutout());
            Insets keyboard = windowInsets.getInsets(WindowInsetsCompat.Type.ime());
            ViewGroup.MarginLayoutParams params = (ViewGroup.MarginLayoutParams) view.getLayoutParams();
            params.leftMargin = bars.left;
            params.topMargin = bars.top;
            params.rightMargin = bars.right;
            params.bottomMargin = Math.max(bars.bottom, keyboard.bottom);
            view.setLayoutParams(params);
            return WindowInsetsCompat.CONSUMED;
        });
    }

    @Override
    public void onPause() {
        super.onPause();
        // Save the sign-in cookie now: Android writes cookies to disk only now and then, and a phone may close the app any time.
        CookieManager.getInstance().flush();
    }
}
