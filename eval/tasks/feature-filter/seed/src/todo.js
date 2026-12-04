export function add(list, text) {
  return [...list, { text, done: false }];
}

export function remove(list, index) {
  return list.filter((_, i) => i !== index);
}
