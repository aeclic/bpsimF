package com.bpsim.documents;

import android.app.Activity;
import android.content.ClipData;
import android.content.ContentProvider;
import android.content.ContentValues;
import android.content.Intent;
import android.database.Cursor;
import android.database.MatrixCursor;
import android.net.Uri;
import android.os.ParcelFileDescriptor;
import android.provider.OpenableColumns;

import java.io.File;
import java.io.FileNotFoundException;
import java.io.FileOutputStream;
import java.io.IOException;
import java.util.List;
import java.util.UUID;

public final class SaveShareProvider extends ContentProvider {
    private static final String MIME = "application/zip";
    private static final String DIRECTORY = "shared-saves";

    public static void share(Activity activity, String name, byte[] bytes) throws IOException {
        if (activity == null || name == null || !name.equals(new File(name).getName())) {
            throw new IOException("Invalid share file name");
        }
        File root = new File(activity.getCacheDir(), DIRECTORY);
        trimOldShares(root);
        String id = UUID.randomUUID().toString();
        File folder = new File(root, id);
        if (!folder.mkdirs()) throw new IOException("Could not create share folder");
        try (FileOutputStream stream = new FileOutputStream(new File(folder, name))) {
            stream.write(bytes);
        }
        Uri uri = new Uri.Builder().scheme("content").authority(activity.getPackageName() + ".bpsaves")
            .appendPath(id).appendPath(name).build();
        Intent send = new Intent(Intent.ACTION_SEND).setType(MIME)
            .putExtra(Intent.EXTRA_STREAM, uri).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
        send.setClipData(ClipData.newRawUri(name, uri));
        activity.runOnUiThread(() -> activity.startActivity(Intent.createChooser(send, "分享存档")));
    }

    private static void trimOldShares(File root) {
        File[] folders = root.listFiles();
        if (folders == null) return;
        long cutoff = System.currentTimeMillis() - 24L * 60L * 60L * 1000L;
        for (File folder : folders) {
            if (folder.lastModified() >= cutoff) continue;
            File[] files = folder.listFiles();
            if (files != null) for (File file : files) file.delete();
            folder.delete();
        }
    }

    private File resolve(Uri uri) {
        List<String> parts = uri.getPathSegments();
        if (parts.size() != 2 || !parts.get(0).matches("[a-f0-9-]{36}")) return null;
        String name = parts.get(1);
        if (!name.endsWith(".zip") || !name.equals(new File(name).getName())) return null;
        File file = new File(new File(new File(getContext().getCacheDir(), DIRECTORY), parts.get(0)), name);
        return file.isFile() ? file : null;
    }

    @Override public boolean onCreate() { return true; }
    @Override public String getType(Uri uri) { return MIME; }

    @Override public Cursor query(Uri uri, String[] projection, String selection, String[] args, String order) {
        File file = resolve(uri);
        if (file == null) return null;
        String[] columns = projection == null ? new String[] {OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE} : projection;
        MatrixCursor cursor = new MatrixCursor(columns);
        MatrixCursor.RowBuilder row = cursor.newRow();
        for (String column : columns) {
            if (OpenableColumns.DISPLAY_NAME.equals(column)) row.add(file.getName());
            else if (OpenableColumns.SIZE.equals(column)) row.add(file.length());
            else row.add(null);
        }
        return cursor;
    }

    @Override public ParcelFileDescriptor openFile(Uri uri, String mode) throws FileNotFoundException {
        File file = resolve(uri);
        if (file == null || !"r".equals(mode)) throw new FileNotFoundException();
        return ParcelFileDescriptor.open(file, ParcelFileDescriptor.MODE_READ_ONLY);
    }

    @Override public Uri insert(Uri uri, ContentValues values) { throw new UnsupportedOperationException(); }
    @Override public int delete(Uri uri, String selection, String[] args) { throw new UnsupportedOperationException(); }
    @Override public int update(Uri uri, ContentValues values, String selection, String[] args) { throw new UnsupportedOperationException(); }
}
