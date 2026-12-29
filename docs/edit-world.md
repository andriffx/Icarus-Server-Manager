# Edit world Icarus dari Windows

Dedicated server berjalan di VPS Linux lewat Docker Compose. Gunakan SSH untuk menghentikan dan
menjalankan server, SFTP untuk transfer file, dan `IcarusProspectEditor.exe` di Windows untuk
mengedit file save world (`.json`).

## 1. Hentikan server dan cadangkan world

Minta pemain keluar setelah perubahan terakhir tersimpan. Masuk ke VPS lewat SSH dan jalankan
perintah berikut dari folder yang berisi `compose.yaml`.

```bash
docker compose stop icarus
docker compose ps -a icarus
```

Tunggu sampai statusnya `Exited`. Lewat SFTP, buka lokasi save berikut dari folder deploy di VPS.

```text
icarus-data/Saved/PlayerData/DedicatedServer/Prospects/
```

Unduh file `.json` world yang ingin diedit. Simpan satu salinan asli di folder `backup` di Windows,
lalu buat salinan kerja di folder `edit`.

## 2. Edit file prospect di Windows

1. Buka `IcarusProspectEditor.exe` dan klik **Open Prospect**.
2. Pilih file dari folder `edit`, lalu ubah pengaturan yang diperlukan.
3. Klik **Save** dan buka kembali file hasil edit untuk memeriksa isinya.

## 3. Unggah file dan jalankan server

Lewat SFTP, unggah file dari folder `edit` untuk mengganti file world di folder `Prospects` di VPS.
Gunakan nama file dan ekstensi yang sama seperti file semula. Setelah transfer selesai,
jalankan server dan pantau lognya.

```bash
docker compose up -d
docker compose logs --tail 100 -f icarus
```

Saat server siap, masuk lewat game, buka world yang diedit, dan periksa hasilnya. Tekan `Ctrl+C`
untuk keluar dari tampilan log.

## Jika world gagal dimuat

Hentikan server dengan `docker compose stop icarus`, unggah kembali file asli dari folder `backup`
ke lokasi semula, lalu jalankan `docker compose up -d`.
