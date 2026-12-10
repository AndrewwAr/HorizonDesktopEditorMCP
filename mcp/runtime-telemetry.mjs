export function readTelemetry(lines, marker, fieldWidths, now) {
  const digitCount = fieldWidths.reduce((sum, width) => sum + width, 0) + 2;
  const record = new RegExp(`\\b${marker}\\s*((?:\\d\\s*){${digitCount - 1}}\\d)(?!\\s*\\d)`, 'gi');
  const samples = lines.flatMap(line => Array.from(line.matchAll(record), match => {
    const digits = match[1].replace(/\s/g, '');
    let offset = 0;
    const values = fieldWidths.map(width => {
      const value = Number(digits.slice(offset, offset + width));
      offset += width;
      return value;
    });
    const checksum = values.reduce((sum, value, index) => (sum + (value % 97) * (index + 1)) % 97, 0);
    return checksum === Number(digits.slice(offset)) ? [values] : [];
  }).flat());
  samples.sort((a, b) => b[0] - a[0]);
  const latest = samples.find(([at]) => at >= now - 6000 && at <= now + 1000);
  return { latest, lastReadable: samples[0], hasReadableSamples: samples.length > 0 };
}
