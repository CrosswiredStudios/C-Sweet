// Offline PDF writer for the pinned forms only. All object references and field
// layouts come from the annual compiler. Never parse a user-selected PDF here.
const TaxPdf = (() => {
  function binary(value) {
    const bytes=new Uint8Array(value.length);
    for(let i=0;i<value.length;i++) bytes[i]=value.charCodeAt(i);
    return bytes;
  }
  const hex = text => "<"+Array.from(text,c=>c.charCodeAt(0).toString(16).padStart(2,"0")).join("")+">";
  const num = n => String(Math.round(n*1000)/1000);
  // Helvetica, in thousandths of an em. Include Latin-1 letters in names.
  const widths = [278,278,355,556,556,889,667,191,333,333,389,584,278,333,278,278,556,556,556,556,556,556,556,556,556,556,278,278,584,584,584,556,1015,667,667,722,722,667,611,778,722,278,500,667,556,833,722,778,667,778,722,667,611,722,667,944,667,667,611,278,278,278,469,556,333,556,556,500,556,556,278,556,556,222,222,500,222,833,556,556,556,556,333,500,278,556,500,722,500,500,500,334,260,334,584,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,667,667,667,667,667,667,1000,722,667,667,667,667,278,278,278,278,722,722,778,778,778,778,778,584,778,722,722,722,722,667,667,611,556,556,556,556,556,556,889,500,556,556,556,556,278,278,278,278,556,556,556,556,556,556,556,584,611,556,556,556,556,500,556,500];
  const width = text => Array.from(text,c=>widths[c.charCodeAt(0)-32]).reduce((a,b)=>a+b,0)/1000;
  function textValue(value) {
    if(!/[^\x00-\x7f]/.test(value)) return hex(value);
    // PDF text strings use UTF-16BE. The appearance font is WinAnsi.
    return "<feff"+Array.from(value,c=>c.charCodeAt(0).toString(16).padStart(4,"0")).join("")+">";
  }
  function stream(attributes, content) {
    return "<< "+attributes+" /Length "+content.length+" >>\nstream\n"+content+"\nendstream";
  }
  function appearance(widget, ink, font=false) {
    const resources=font ? "/Font << /F0 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >> >>" : "";
    return stream("/Type /XObject /Subtype /Form /BBox [0 0 "+widget.w+" "+widget.h+
      "] /Resources << "+resources+" >>",ink);
  }
  function tick(widget) {
    // Draw an actual mark, including in readers without Zapf Dingbats.
    return appearance(widget,"q "+widget.w+" 0 0 "+widget.h+" 0 0 cm 0 G 0.13 w 1 J 1 j 0.18 0.51 m 0.42 0.25 l 0.84 0.78 l S Q");
  }
  function lettering(widget, field, value) {
    const {w,h,align}=widget;
    const rows=value.split("\n"), longest=Math.max(...rows.map(width));
    const size=Math.min(widget.size,(h-1)/(rows.length*1.08),field.comb?w/field.limit:(w-2)/longest);
    if(!Number.isFinite(size) || size<5.5) throw Error("The entry would be too small to read.");
    let ink="q BT /F0 "+num(size)+" Tf 0 0 0.38 rg\n";
    function show(x,y,str) {
      ink+="1 0 0 1 "+num(x)+" "+num(y)+" Tm "+hex(str)+" Tj\n";
    }
    rows.forEach((line,i)=>{
      const y=h/2+((rows.length-1)/2-i)*size*1.08-size*0.29;
      if(field.comb) {
        // The 1040 draws two group dividers in each SSN box. Center
        // digits inside the three groups, not across those printed lines.
        const [a,b]=field.dividers;
        [...line].forEach((c,j)=>{
          const center=j<3 ? (j+.5)*a/3 : j<5 ? a+(j-2.5)*(b-a)/2 : b+(j-4.5)*(w-b)/4;
          show(center-width(c)*size/2,y,c);
        });
      } else {
        const left=w-width(line)*size;
        show(align===2?left-1:align===1?left/2:1,y,line);
      }
    });
    return appearance(widget,ink+"ET Q",true);
  }
  function datasets(packet, values) {
    let pos=0, out="";
    for(const [leaf,[a,b]] of Object.entries(packet.slots).sort((x,y)=>x[1][0]-y[1][0])) {
      if(!values.has(leaf)) continue;
      const escaped=values.get(leaf).replace(/[^\x20-\x7e]|[&<>]/g,c=>"&#"+c.charCodeAt(0)+";");
      out+=packet.raw.slice(pos,a)+"<"+leaf+">"+escaped+"</"+leaf+">";
      pos=b;
    }
    return stream("",out+packet.raw.slice(pos));
  }
  function fill(data, doc, entries) {
    const kind=template(doc), asset=data.originals[kind], plan=JSON.parse(atob(asset.plan));
    const original=atob(asset.bytes);
    if(original.length!==asset.length || !original.startsWith("%PDF-") ||
        !new RegExp("startxref\\s+"+plan.prev+"\\s+%%EOF\\s*$").test(original.slice(-80))) throw Error("The original PDF is missing or incomplete.");
    const objects=new Map(), values=new Map();
    let size=plan.size;
    function write(id,content) {
      if(objects.has(id)) throw Error("Duplicate PDF object.");
      objects.set(id,content);
      return id+" 0 R";
    }
    for(const {key,name,value} of entries) {
      try {
        const field=plan.fields[key], binding=data.maps[kind][key];
        if(!field || !binding || name!==binding[0] || typeof value!=="string" || !value.length ||
           (field.state && value!==binding[1])) throw Error("Unexpected field or selection.");
        if(!field.state && (!/^[\x20-\x7e\u00c0-\u00ff\n]+$/.test(value) ||
           (!field.multiline && value.includes("\n")) || (field.limit && value.length>field.limit)))
          throw Error("Unsupported character, line break or field length.");
        const token=field.state || textValue(value);
        if(field.leaf) {
          if(values.has(field.leaf)) throw Error("Conflicting entries.");
          values.set(field.leaf,value);
        }
        if(field.parent) write(field.id,atob(field.parent)+" /V "+token+" >>");
        for(const widget of field.widgets) {
          let body=atob(widget.prefix);
          if(!field.parent) body+=" /V "+token;
          if(field.state) {
            const on=write(size++,tick(widget)), off=write(size++,appearance(widget,"q Q"));
            body+=" /AS "+token+" /AP << /N << "+token+" "+on+" /Off "+off+" >> >>";
          } else {
            body+=" /AP << /N "+write(size++,lettering(widget,field,value))+" >>";
          }
          write(widget.id,body+" >>");
        }
      } catch(error) {
        throw Error(doc+" · "+key+" · "+error.message+" Check the original and complete this field manually if necessary.");
      }
    }
    if(plan.xfa) write(plan.xfa.id,datasets(plan.xfa,values));
    // Append one incremental section. Previous contents, signatures and
    // references to untouched original pages are preserved byte for byte.
    let changes="\n", index="xref\n0 1\n0000000000 65535 f \n";
    for(const [id,body] of [...objects].sort(([a],[b])=>a-b)) {
      const offset=original.length+changes.length;
      index+=id+" 1\n"+String(offset).padStart(10,"0")+" 00000 n \n";
      changes+=id+" 0 obj\n"+body+"\nendobj\n";
    }
    const start=original.length+changes.length;
    const nonce=crypto.getRandomValues(new Uint8Array(16));
    const trailer="trailer\n<< /Size "+size+" /Root "+plan.root+" 0 R /Info "+plan.info+" 0 R /Prev "+plan.prev+
      " /ID [<"+plan.fileId+"> "+hex(String.fromCharCode(...nonce))+"] >>\nstartxref\n"+start+"\n%%EOF\n";
    return binary(original+changes+index+trailer);
  }

  // Static attachment pages use the same reviewed rows as the print view.
  // Only hex-encoded text enters the PDF stream. All offsets count ASCII bytes.
  function statement(spec) {
    const {year,title,subtitle,details,rows,identified}=spec;
    if(!Number.isInteger(year) || year<1900 || year>9999 || details.length>6 ||
        !rows.length || rows.length>10) throw Error("Check the attachment layout and year.");
    const navy="0.08 0.16 0.23", accent="0.04 0.32 0.31", mute="0.25 0.31 0.37";
    let ink="";
    function text(value,x,y,max,size,colour=navy,right=false) {
      if(typeof value!=="string" || !/^[\x20-\x7e\u00b7\u00c0-\u00ff]+$/.test(value))
        throw Error("Unsupported character in a statement.");
      const units=width(value.replaceAll("·","."));
      const font=Math.min(size,max/units);
      if(!Number.isFinite(font) || font<8) throw Error("An entry is too long to print on the statement.");
      ink+="BT /F0 "+num(font)+" Tf "+colour+" rg 1 0 0 1 "+num(right?x-units*font:x)+" "+y+" Tm "+hex(value)+" Tj ET\n";
    }
    function rule(y,weight=0.45,colour="0.74 0.78 0.8") {
      ink+=colour+" RG "+weight+" w 48 "+y+" m 564 "+y+" l S\n";
    }
    text("TAX YEAR "+year,48,741,210,10,accent);
    text(spec.id.startsWith("CA")?"CALIFORNIA   /   LLC":"FEDERAL   /   PARTNERSHIP",564,741,260,10,accent,true);
    rule(728,1.4,accent);
    text(title,48,690,516,22);
    text(subtitle,48,666,516,13,mute);
    details.forEach((detail,i)=>text(detail,48,625-i*22,516,11));
    const y=625-details.length*22-18;
    ink+=navy+" rg 48 "+(y-10)+" 516 30 re f\n";
    text("Item",60,y,300,11,"1 1 1");
    text("Amount (USD)",552,y,155,11,"1 1 1",true);
    rows.forEach(([label,amount],i)=>{
      if(!Number.isSafeInteger(amount)) throw Error("Recheck whole-dollar statement amounts.");
      const baseline=y-31-i*31;
      text(label,60,baseline,335,11);
      text(amount.toLocaleString("en-US"),552,baseline,145,11,navy,true);
      rule(baseline-10);
    });
    rule(85,0.7,accent);
    text(identified?"Private review copy. Check against the related return before use.":
      "Incomplete review copy. Add identifying details before use.",48,64,428,10,mute);
    text("1 of 1",564,64,60,10,mute,true);
    const objects=[
      "<< /Type /Catalog /Pages 2 0 R >>",
      "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
      "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F0 4 0 R >> >> /Contents 5 0 R >>",
      "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
      stream("",ink)
    ];
    let body="%PDF-1.4\n", xref="xref\n0 "+(objects.length+1)+"\n0000000000 65535 f \n";
    objects.forEach((object,index)=>{
      xref+=String(body.length).padStart(10,"0")+" 00000 n \n";
      body+=(index+1)+" 0 obj\n"+object+"\nendobj\n";
    });
    return binary(body+xref+"trailer\n<< /Size "+(objects.length+1)+" /Root 1 0 R >>\nstartxref\n"+body.length+"\n%%EOF\n");
  }

  // Store without recompressing the already-compressed agency PDFs. Paths
  // contain form IDs only. No names, identifiers, tax amounts or user paths.
  const crcTable=Uint32Array.from({length:256},(_,v)=>{
    for(let i=0;i<8;i++) v=(v>>>1)^((v&1)?0xedb88320:0);
    return v;
  });
  function bundle(data, docs, attachments=[]) {
    const files=[], directory=[];
    let offset=0, length=0;
    const word=v=>[v&255,(v>>>8)&255], long=v=>[...word(v),...word(v>>>16)];
    const ids=new Set();
    function append(doc,bytes) {
      if(!/^[A-Za-z0-9-]+$/.test(doc) || ids.has(doc)) throw Error("Unexpected or duplicate document ID.");
      ids.add(doc);
      const path=(doc.startsWith("CA") || doc==="A" && data.stateOnlyScheduleA?"California/":"Federal/")+doc+"-review.pdf";
      const name=binary(path);
      let crc=0xffffffff;
      for(const byte of bytes) crc=crcTable[(crc^byte)&255]^(crc>>>8);
      const meta=[...word(20),0,0,0,0,0,0,...word(33),...long(~crc),...long(bytes.length),...long(bytes.length),...word(name.length),0,0];
      const local=new Uint8Array([80,75,3,4,...meta,...name]);
      const central=new Uint8Array([80,75,1,2,20,0,...meta,0,0,0,0,0,0,0,0,0,0,...long(offset),...name]);
      files.push(local,bytes);
      directory.push(central);
      offset+=local.length+bytes.length;
      length+=central.length;
    }
    for(const [doc,entries] of Object.entries(docs)) append(doc,fill(data,doc,entries));
    for(const page of attachments) append(page.id,statement(page));
    const count=word(directory.length);
    return new Blob([...files,...directory,new Uint8Array([80,75,5,6,0,0,0,0,...count,...count,...long(length),...long(offset),0,0])],
      {type:"application/zip"});
  }
  return {fill,bundle};
})();
