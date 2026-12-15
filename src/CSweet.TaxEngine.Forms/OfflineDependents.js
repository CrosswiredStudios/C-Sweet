// Private answers complete an already reconciled qualifying-child count.
// They never add a dependent or change the agent's calculated credits.
const DependentReview = (()=>{
  function policy(data) {
    const rules=data.assembly.dependents;
    if(rules?.method!=="qualifying-child-v1" || !Number.isInteger(data.kids) ||
       data.kids<0 || data.kids>rules.slots || rules.creditUnder>rules.eicSkipUnder)
      throw Error("Check the qualifying child rules. Get a new kit for this year.");
    return rules;
  }

  function residencyChoices(year,rules) {
    const months=Array.from({length:12-rules.residenceFloor+1},(_,i)=>[String(12-i),(12-i)+" months"]);
    return [...months,["overHalf","Over half the year, under "+rules.residenceFloor+" months"],
      ["born","Born in "+year+" · over half of life this year"],
      ["review","Other or unsure"]];
  }

  function entries(data,person,add) {
    const {kids,childReview:answers}=data, rules=policy(data), year=data.assembly.year;
    if(person && (!Array.isArray(person.children) || person.children.length!==kids))
      throw Error("Match every child in the review to the same child in the identity section.");
    if(!kids && answers===undefined) return;
    if(!Array.isArray(answers) || answers.length!==kids)
      throw Error("Complete the review for every qualifying child.");
    const residences=new Set(residencyChoices(year,rules).map(([key])=>key));
    for(let i=0;i<kids;i++) {
      const row=answers[i], who="Child "+(i+1);
      if(!row || !residences.has(row.residence) || !["yes","no"].includes(row.student) ||
         !["yes","no"].includes(row.disabled))
        throw Error(who+" · Check time in your home, student status and disability separately.");
      if(row.residence==="review")
        throw Error(who+" · Review residency separately before using these credits. Correct the counts in TaxPrep if needed.");
      const newborn=row.residence==="born";
      if(person) {
        const dob=person.children[i]?.dob;
        if(typeof dob!=="string" || !/^\d{4}-\d\d-\d\d$/.test(dob) || !Number.isFinite(Date.parse(dob)) ||
           new Date(dob).toISOString().slice(0,10)!==dob ||
           dob.slice(0,4)<=String(year-rules.creditUnder) || dob>year+"-12-31" ||
           ![person.primary,person.spouse].some(a=>a && a.dob<dob))
          throw Error(who+" · Verify age at year-end and that the child is younger than at least one filer.");
        if(newborn!==(dob.slice(0,4)===String(year)))
          throw Error(who+" · Check the birth year against the time in your home. Use the born in "+year+" option for a newborn.");
      }
      if(newborn && row.student==="yes")
        throw Error(who+" · Check student status for a newborn.");
      for(const key of ["resident","us","ctc"]) add("1040",key+i,true);
      for(const key of ["student","disabled"]) if(row[key]==="yes") add("1040",key+i,true);
      // All children in this method qualify for the line 3 age shortcut.
      if(data.lines.EIC) add("EIC","months"+i,newborn?12:row.residence==="overHalf"?rules.residenceFloor:row.residence);
    }
  }

  function mount(box,data,put,changed) {
    const year=data.assembly.year, rules=policy(data);
    put(box,"h3","Your qualifying children · Form 1040");
    put(box,"p","Keep the same order for child care, identity and both returns. These answers appear in downloads even when names are blank. Leave medical and school records out of this guide.");
    put(box,"p","Count time in your U.S. home, including qualifying temporary absences. For a newborn, select Born in "+year+" if your home was the child’s home for more than half their time alive that year. Stop for shared claims, custody exceptions or a child who died.");
    const help=put(box,"details","");
    put(help,"summary","How to check student and disability status");
    put(help,"p","Full-time student · The school counted the child as full time for part of at least "+rules.studentMonths+" different months in "+year+". Elementary and secondary schools count. The months can be separate. Exclude online-only and correspondence schools and on-the-job training. Full-time farm training through a qualifying school or state or local government can count.");
    put(help,"p","Permanent and total disability · A physical or mental condition prevented substantial gainful activity during "+year+". A doctor determined it lasted or is expected to last at least "+rules.disabilityMonths+" continuous months or lead to death. Verify both tests in the Form 1040 instructions.");
    const yesNo=[["yes","Yes"],["no","No"]];
    const fields=Array.from({length:data.kids},(_,i)=>{
      const group=put(box,"fieldset","");
      put(group,"legend","Child "+(i+1));
      function ask(key,label,choices) {
        const field=put(put(group,"label",label),"select","");
        field.id="child"+key+i;
        field.autocomplete="off";
        field.required=true;
        for(const [value,text] of [["","Choose…"],...choices]) put(field,"option",text).value=value;
        field.onchange=changed;
        return field;
      }
      return {
        residence:ask("Residence","Time in your U.S. home",residencyChoices(year,rules)),
        student:ask("Student","Full-time student",yesNo),
        disabled:ask("Disabled","Permanently and totally disabled",yesNo)
      };
    });
    return {
      read:()=>fields.map(row=>Object.fromEntries(Object.entries(row).map(([k,v])=>[k,v.value]))),
      reset(){for(const row of fields) for(const field of Object.values(row)) field.value="";}
    };
  }
  return {entries,mount};
})();
