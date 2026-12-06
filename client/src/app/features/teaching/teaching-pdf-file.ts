/** Writing a PDF whose pages are JPEG pictures; no PDF library is needed. */

/** A PDF string that keeps any script (Hindi, ₹): UTF-16 with a byte-order mark, as hex. */
function pdfText(text: string): string {
  let hex = 'FEFF';
  for (let i = 0; i < text.length; i++) hex += text.charCodeAt(i).toString(16).padStart(4, '0');
  return `<${hex}>`;
}

/** One page of a picture-only PDF: a JPEG, its size in pixels, and the page size in points. */
export interface PdfPicturePage {
  data: Uint8Array;
  pxW: number;
  pxH: number;
  ptW: number;
  ptH: number;
}

/** A PDF whose pages are JPEG pictures, each filling its page. */
export function buildPdf(images: PdfPicturePage[], title: string, author: string): Blob {
  const parts: Uint8Array[] = [];
  const offsets: number[] = [];
  let length = 0;
  const push = (part: string | Uint8Array) => {
    const bytes = typeof part === 'string' ? Uint8Array.from(part, ch => ch.charCodeAt(0) & 0xff) : part;
    parts.push(bytes);
    length += bytes.length;
  };
  const object = (n: number, ...body: (string | Uint8Array)[]) => {
    offsets[n] = length;
    push(`${n} 0 obj\n`);
    body.forEach(push);
    push('\nendobj\n');
  };

  // 1 catalog, 2 page tree, 3 info; then page, contents and picture for each page.
  const first = 4;
  const pageIds = images.map((_, i) => first + i * 3);
  push('%PDF-1.4\n%âãÏÓ\n');
  object(1, '<< /Type /Catalog /Pages 2 0 R >>');
  object(2, `<< /Type /Pages /Count ${images.length} /Kids [${pageIds.map(id => `${id} 0 R`).join(' ')}] >>`);
  object(3, `<< /Title ${pdfText(title)} /Author ${pdfText(author)} /Producer (Ojas) /Creator (Ojas Teaching Studio) >>`);
  images.forEach(({ data, pxW, pxH, ptW, ptH }, i) => {
    const page = pageIds[i];
    const [w, h] = [ptW.toFixed(2), ptH.toFixed(2)];
    const content = `q ${w} 0 0 ${h} 0 0 cm /P0 Do Q`;
    object(page, `<< /Type /Page /Parent 2 0 R /MediaBox [0 0 ${w} ${h}] /Resources << /XObject << /P0 ${page + 2} 0 R >> >> /Contents ${page + 1} 0 R >>`);
    object(page + 1, `<< /Length ${content.length} >>\nstream\n${content}\nendstream`);
    object(page + 2,
      `<< /Type /XObject /Subtype /Image /Width ${pxW} /Height ${pxH} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length ${data.length} >>\nstream\n`,
      data, '\nendstream');
  });
  const count = first + images.length * 3;
  const xref = length;
  let table = `xref\n0 ${count}\n0000000000 65535 f \n`;
  for (let n = 1; n < count; n++) table += `${String(offsets[n]).padStart(10, '0')} 00000 n \n`;
  push(table);
  push(`trailer\n<< /Size ${count} /Root 1 0 R /Info 3 0 R >>\nstartxref\n${xref}\n%%EOF\n`);
  return new Blob(parts as BlobPart[], { type: 'application/pdf' });
}
