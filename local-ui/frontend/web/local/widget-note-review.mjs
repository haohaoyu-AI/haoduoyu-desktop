import {beijingDay,LOCAL_SCOPE} from './common.mjs';

// Notes saved from the desktop widget that still need the owner's look in the main window.
// One index row in `meta` lists them, so checks read a single row instead of scanning every
// receipt and cache entry in `meta` (which only grows).
const indexKey=JSON.stringify([LOCAL_SCOPE,'widget-note-review-index']);
const readIndex=async tx=>{
  const row=await tx.get('meta',indexKey);
  return Array.isArray(row?.notes)?row.notes:[];
};

/** Runs inside the note's own create transaction. */
export async function markWidgetNote(tx,row){
  const notes=(await readIndex(tx)).filter(note=>note.id!==row.id);
  await tx.put('meta',{key:indexKey,notes:[...notes,{id:row.id,date:row.date}]});
}

export const acknowledgeWidgetNote=(db,id)=>db.transaction(['meta'],'readwrite',async tx=>{
  const notes=await readIndex(tx);
  if(notes.some(note=>note.id===id))await tx.put('meta',{key:indexKey,notes:notes.filter(note=>note.id!==id)});
});

export async function olderWidgetNotes(db,day=beijingDay(Date.now())){
  return db.transaction(['meta','entities'],'readonly',async tx=>{
    const notes=[];
    for(const marker of await readIndex(tx)){
      if(typeof marker?.date!=='string' || marker.date>=day)continue;
      const row=await tx.get('entities',JSON.stringify([LOCAL_SCOPE,'note_entry',marker.id]));
      if(row && !row.value.deleted_at)notes.push(row.value);
    }
    return notes;
  });
}
