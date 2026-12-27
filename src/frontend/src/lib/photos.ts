/** Fotos je Nachricht (Grenze des Servers). */
export const MAX_PHOTOS = 4;

/** Groß genug, um Handschrift und Screenshots zu lesen, klein genug fürs Mobilnetz. */
const MAX_EDGE = 2000;

/** Verkleinert ein Foto und wandelt es in JPEG um (Data-URL). Dreht es dabei richtig herum. */
export async function preparePhoto(file: Blob): Promise<string> {
  const url = URL.createObjectURL(file);
  try {
    const img = new Image();
    img.src = url;
    await img.decode();
    const scale = Math.min(1, MAX_EDGE / Math.max(img.naturalWidth, img.naturalHeight));
    const canvas = document.createElement("canvas");
    canvas.width = Math.max(1, Math.round(img.naturalWidth * scale));
    canvas.height = Math.max(1, Math.round(img.naturalHeight * scale));
    const ctx = canvas.getContext("2d");
    if (!ctx) throw new Error("no canvas");
    ctx.fillStyle = "#fff"; // JPEG kennt keine Transparenz.
    ctx.fillRect(0, 0, canvas.width, canvas.height);
    ctx.drawImage(img, 0, 0, canvas.width, canvas.height);
    return canvas.toDataURL("image/jpeg", 0.85);
  } finally {
    URL.revokeObjectURL(url);
  }
}
