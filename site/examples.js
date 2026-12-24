'use strict';
const sampleTitles = {
  journal1: {en: 'Northern fjords', es: 'Fiordos del norte'},
  journal2: {en: 'After sunset', es: 'Tras la puesta de sol'},
  journal3: {en: 'Alpine lakes', es: 'Lagos alpinos'},
  files: {en: 'Field trip', es: 'Excursión'},
  notes: {en: 'Trip checklist', es: 'Lista de viaje'},
  posters: {en: 'Studio North'},
  music: {en: 'Afterglow'},
  code: {en: 'layout.ts'},
  terminal: {en: 'north'}
};
function sampleTitle(kind, lang) {
  return sampleTitles[kind][lang] ?? sampleTitles[kind].en;
}
